# Contribuindo com o SimpleFinance

Use o .NET SDK 10 e o Node.js 26 com npm. Execute os comandos a partir da raiz do
repositório. A suíte usa dados sintéticos e funciona sem Docker, PostgreSQL instalado
ou credenciais externas.

## Instalação e build

```sh
dotnet restore SimpleFinance.sln
npm --prefix frontend ci
dotnet build SimpleFinance.sln --configuration Release --no-restore
npm --prefix frontend run build
```

O Vite grava a SPA em `frontend/dist/`. A [configuração para executar o app](README.md#primeiros-passos)
usa PostgreSQL 17 com pgvector. ASP.NET Core lê a configuração do processo. Vite lê
`VITE_API_BASE_URL` durante a compilação. O `.env` na raiz serve à interpolação do Compose.

## Lint e verificação de tipos

```sh
npm --prefix frontend run lint
npm --prefix frontend run typecheck
node scripts/check-style-coverage.mjs
node scripts/check-style-contrast.mjs
node scripts/check-reachable.mjs
node scripts/build-icon-subset.mjs --check
```

O type check cobre o app, a configuração do Vite e os testes de navegador. A compilação
da solução verifica os tipos do backend.

## Testes

Depois do build Release, rode xUnit e os testes de JavaScript e TypeScript.

```sh
node scripts/test.mjs backend
node --test --test-concurrency=1 "scripts/*.test.mjs"
```

O runner aplica as migrations no PostgreSQL em memória (PGlite com pgvector). Os testes HTTP
do xUnit usam TestServer e simulam provedores externos. Para rodar um subconjunto, use
`node scripts/test.mjs backend --filter FullyQualifiedName~TransactionPersistenceTests`.
Defina `SIMPLEFINANCE_TEST_PERFORMANCE=1` para habilitar a asserção de tempo do teste de regex.

Para os testes de navegador, instale o Chromium headless do Playwright uma vez. No Linux,
acrescente `--with-deps` à instalação se precisar das bibliotecas do sistema.

```sh
node frontend/node_modules/@playwright/test/cli.js install --only-shell chromium
npm --prefix frontend run e2e
```

A suíte inicia a API e o Vite em portas de loopback livres, cria a conta de teste pela
tela inicial e carrega os dados de `frontend/e2e/seed.sql`. Relatórios e traces ficam em
`.e2e-out/`. O [workflow de testes](.github/workflows/test.yml) executa as verificações
em Linux e Windows.

## Organização do código

| Caminho | Conteúdo |
| --- | --- |
| `src/SimpleFinance.Api/` | Inicialização, rotas HTTP, autenticação e validação de requisições |
| `src/SimpleFinance.Application/` e `src/SimpleFinance.Domain/` | Contratos, regras de negócio, entidades e enums |
| `src/SimpleFinance.Infrastructure/` | Persistência, migrations, relatórios, jobs e clientes de provedores |
| `frontend/src/` | SPA React, telas por domínio, traduções e estilos |
| `tests/SimpleFinance.UnitTests/` | Testes unitários e de integração do backend |
| `frontend/e2e/` | Testes Chromium headless e dados sintéticos |
| `scripts/` | Ferramentas, verificações do frontend e testes de JavaScript e TypeScript |

Consulte [Arquitetura](docs/ARCHITECTURE.md) para localizar os pontos de entrada. Mudanças de
comportamento devem incluir testes de regressão. Use dados sintéticos e simuladores para
integrações. Mantenha as mudanças pendentes na seção Unreleased do [CHANGELOG](CHANGELOG.md).
