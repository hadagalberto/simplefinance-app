using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using SimpleFinance.UnitTests.Auth;

namespace SimpleFinance.UnitTests.Api;

public class DocumentedRoutesTests
{
    [Theory]
    [InlineData("PRD-SimpleFinance.md")]
    [InlineData("PRD-SimpleFinance-IA.md")]
    public void PrdRoutesMatchTheRunningApp(string filename)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs", filename));
        var examples = Regex.Matches(File.ReadAllText(path), @"^(GET|POST|PUT|PATCH|DELETE)\s+(/api/[^\s?#]+)",
            RegexOptions.Multiline);
        Assert.NotEmpty(examples);

        using var factory = new AuthApiFactory();
        using var client = factory.CreateClient();
        var source = factory.Services.GetRequiredService<EndpointDataSource>();
        var routes = source.Endpoints.OfType<RouteEndpoint>()
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                .Select(method => (Method: method, Path: Normalize(endpoint.RoutePattern.RawText!))) ?? [])
            .ToHashSet();

        // The PRDs specify the public method and path. The catalog omits route constraints
        // such as :guid and allows a trailing slash on a route group.
        foreach (Match example in examples)
        {
            var method = example.Groups[1].Value;
            var route = example.Groups[2].Value;
            Assert.True(routes.Contains((method, route)), $"Missing documented route {method} {route}.");
        }
    }

    private static string Normalize(string path) => Regex.Replace(path.TrimEnd('/'), @":guid(?=})", "");
}
