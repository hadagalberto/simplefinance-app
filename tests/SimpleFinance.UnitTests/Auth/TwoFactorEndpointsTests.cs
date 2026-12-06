using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.UnitTests.Auth;

/// <summary>
/// End-to-end HTTP tests for AUTH-03's 2FA surface (/2fa/enable, /2fa/activate, /2fa/verify),
/// against the real Minimal API pipeline backed by an isolated EF Core InMemory database
/// (see AuthApiFactory).
/// </summary>
public class TwoFactorEndpointsTests
{
    private const string SetupEmail = "owner@example.com";
    private const string SetupPassword = "correcthorsebatterystaple";
    private const string SetupName = "Owner";

    private static Task<HttpResponseMessage> SetupUserAsync(HttpClient client) =>
        client.PostAsJsonAsync("/api/auth/setup", new { name = SetupName, email = SetupEmail, password = SetupPassword });

    private static async Task<string> LoginAndGetAccessTokenAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage AuthedPost(string accessToken, string path, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static string ComputeTotpCode(string base32Secret)
    {
        var keyBytes = Base32Encoding.ToBytes(base32Secret);
        var totp = new Totp(keyBytes, step: 30, totpSize: 6);
        return totp.ComputeTotp(DateTime.UtcNow);
    }

    private static async Task<(string Secret, List<string> RecoveryCodes)> EnableAndActivateTwoFactorAsync(HttpClient client)
    {
        var accessToken = await LoginAndGetAccessTokenAsync(client);

        var enableResponse = await client.SendAsync(AuthedPost(accessToken, "/api/auth/2fa/enable"));
        var enableBody = await enableResponse.Content.ReadFromJsonAsync<JsonElement>();
        var secret = enableBody.GetProperty("secret").GetString()!;
        var code = ComputeTotpCode(secret);

        var activateResponse = await client.SendAsync(AuthedPost(accessToken, "/api/auth/2fa/activate", new { code }));
        var activateBody = await activateResponse.Content.ReadFromJsonAsync<JsonElement>();
        var recoveryCodes = activateBody.GetProperty("recoveryCodes").EnumerateArray()
            .Select(e => e.GetString()!)
            .ToList();

        return (secret, recoveryCodes);
    }

    [Fact]
    public async Task EnabledTwoFactor_CannotBeReenrolledWithAnExistingBearerToken()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var bearer = await LoginAndGetAccessTokenAsync(client);
        var (secret, _) = await EnableAndActivateTwoFactorAsync(client);

        // A bearer token establishes a session. It must not replace the already enrolled factor.
        using var enable = AuthedPost(bearer, "/api/auth/2fa/enable");
        using var enableResponse = await client.SendAsync(enable);
        using var activate = AuthedPost(bearer, "/api/auth/2fa/activate", new { code = ComputeTotpCode(secret) });
        using var activateResponse = await client.SendAsync(activate);
        Assert.Equal(HttpStatusCode.Conflict, enableResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, activateResponse.StatusCode);

        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var pendingToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingToken").GetString();
        using var verify = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code = ComputeTotpCode(secret) });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
    }

    [Fact]
    public async Task Verify_FixedWindowCapsAttemptsAtTenEvenWithChangingSubmittedTokens()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        await EnableAndActivateTwoFactorAsync(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var pendingToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingToken").GetString()!;

        // Invalid challenges must not consume the account's attempt budget. Only challenges
        // issued after password verification should be allowed to spend it.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/2fa/verify", new
            {
                pendingToken = $"invalid-pending-token-{attempt}",
                code = "?",
            });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        for (var attempt = 0; attempt < 11; attempt++)
        {
            using var response = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code = "?" });
            Assert.Equal(attempt < 10 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests,
                response.StatusCode);
        }
    }

    [Fact]
    public async Task Activate_RevokesPasswordOnlyRefreshSessionsAndKeepsTheVerifiedBrowserSignedIn()
    {
        using var factory = new AuthApiFactory();
        using var enrollment = factory.CreateClient();
        using var passwordOnly = factory.CreateClient();
        await SetupUserAsync(enrollment);
        await LoginAndGetAccessTokenAsync(passwordOnly);
        await EnableAndActivateTwoFactorAsync(enrollment);

        // The PRD requires 2FA once activated. A pre-enrollment refresh cookie cannot keep
        // issuing access tokens, while the browser that submitted the TOTP code can refresh.
        using var rejected = await passwordOnly.PostAsync("/api/auth/refresh", null);
        using var accepted = await enrollment.PostAsync("/api/auth/refresh", null);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task Verify_AcceptedTotpCodeCannotIssueAnotherSession()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var (secret, _) = await EnableAndActivateTwoFactorAsync(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var pendingToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingToken").GetString();
        var code = ComputeTotpCode(secret);

        // RFC 6238 section 5.2 permits a code once per accepted step, including within the
        // drift window. https://www.rfc-editor.org/rfc/rfc6238#section-5.2
        using var first = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var replay = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.False(replay.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task PendingToken_IsRejectedByTheBearerAuthenticationHandler()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        await EnableAndActivateTwoFactorAsync(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var pendingToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("pendingToken").GetString()!;

        // A signed challenge is an unfinished login. The middleware must challenge it before
        // endpoints such as Hangfire can use the principal as a fully authenticated identity.
        using var request = AuthedPost(pendingToken, "/api/auth/2fa/enable");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task Enable_Authenticated_ReturnsSecretUriAndQrCode_WithoutEnablingTwoFactor()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var accessToken = await LoginAndGetAccessTokenAsync(client);

        var response = await client.SendAsync(AuthedPost(accessToken, "/api/auth/2fa/enable"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var secret = body.GetProperty("secret").GetString();
        Assert.False(string.IsNullOrEmpty(secret));
        Assert.Contains("otpauth://totp/", body.GetProperty("otpauthUri").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("qrCodePngBase64").GetString()));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var user = await db.Users.SingleAsync();
        Assert.False(user.TotpEnabled);
        Assert.False(string.IsNullOrEmpty(user.TotpSecret));
        // Stored value must be the encrypted form, never the plaintext secret returned to the caller.
        Assert.NotEqual(secret, user.TotpSecret);
    }

    [Fact]
    public async Task Activate_CorrectCode_EnablesTwoFactorAndReturns8RecoveryCodes()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);

        var (_, recoveryCodes) = await EnableAndActivateTwoFactorAsync(client);

        Assert.Equal(8, recoveryCodes.Count);
        Assert.Equal(8, recoveryCodes.Distinct().Count());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var user = await db.Users.SingleAsync();
        Assert.True(user.TotpEnabled);
    }

    [Fact]
    public async Task Activate_WrongCode_Returns400AndDoesNotEnableTwoFactor()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var accessToken = await LoginAndGetAccessTokenAsync(client);

        await client.SendAsync(AuthedPost(accessToken, "/api/auth/2fa/enable"));

        var activateResponse = await client.SendAsync(AuthedPost(accessToken, "/api/auth/2fa/activate", new { code = "000000" }));

        Assert.Equal(HttpStatusCode.BadRequest, activateResponse.StatusCode);
        var body = await activateResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_totp_code", body.GetProperty("error").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var user = await db.Users.SingleAsync();
        Assert.False(user.TotpEnabled);
    }

    [Fact]
    public async Task FullFlow_EnableActivateLoginVerifyWithTotp_CompletesSessionWithRealTokens()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var (secret, _) = await EnableAndActivateTwoFactorAsync(client);

        var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var loginBody = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(loginBody.GetProperty("requiresTwoFactor").GetBoolean());
        var pendingToken = loginBody.GetProperty("pendingToken").GetString()!;

        var verifyCode = ComputeTotpCode(secret);
        var verifyResponse = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code = verifyCode });

        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
        var verifyBody = await verifyResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(verifyBody.GetProperty("requiresTwoFactor").GetBoolean());
        Assert.False(string.IsNullOrEmpty(verifyBody.GetProperty("accessToken").GetString()));
        Assert.True(verifyResponse.Headers.TryGetValues("Set-Cookie", out var cookies));
        Assert.Contains(cookies!, c => c.StartsWith("refresh_token=", StringComparison.Ordinal));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SimpleFinanceDbContext>();
        var user = await db.Users.SingleAsync();
        Assert.NotNull(user.LastLoginAt);
    }

    [Fact]
    public async Task FullFlow_VerifyWithRecoveryCode_CompletesSessionAndCodeCannotBeReused()
    {
        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        await SetupUserAsync(client);
        var (_, recoveryCodes) = await EnableAndActivateTwoFactorAsync(client);
        var recoveryCode = recoveryCodes[0];

        var loginResponse = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var loginBody = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var pendingToken = loginBody.GetProperty("pendingToken").GetString()!;

        var verifyResponse = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken, code = recoveryCode });
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);

        // Reusing the same recovery code (via a fresh pending token from a second login) must
        // fail with a distinguishable error, not the generic invalid-TOTP-code error.
        var secondLoginResponse = await client.PostAsJsonAsync("/api/auth/login", new { email = SetupEmail, password = SetupPassword });
        var secondLoginBody = await secondLoginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var secondPendingToken = secondLoginBody.GetProperty("pendingToken").GetString()!;

        var reuseResponse = await client.PostAsJsonAsync("/api/auth/2fa/verify", new { pendingToken = secondPendingToken, code = recoveryCode });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResponse.StatusCode);
        var reuseBody = await reuseResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("recovery_code_already_used", reuseBody.GetProperty("error").GetString());
    }
}
