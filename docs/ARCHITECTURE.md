# Arquitetura do SimpleFinance

O SimpleFinance é um app de finanças pessoais auto-hospedado para um usuário. A Pluggy (Open Finance Brasil) fornece contas, cartões, transações e investimentos. O app consolida esses dados para extrato, orçamento, patrimônio, recorrências, metas, relatórios e alertas. A camada de IA é opcional. Os requisitos estão nos PRDs [do produto](PRD-SimpleFinance.md) e [da IA](PRD-SimpleFinance-IA.md).

| Componente | Ponto de entrada e responsabilidade |
| --- | --- |
| API | [`Program.cs`](../src/SimpleFinance.Api/Program.cs) configura ASP.NET Core, autenticação JWT, rate limiting, migrations e Hangfire. `Endpoints/` reúne as rotas da API, incluindo autenticação, webhook da Pluggy e chat por SSE. |
| Domínio e aplicação | `SimpleFinance.Domain` define entidades e enums. `SimpleFinance.Application` define contratos, validação de comandos e regras reutilizáveis como cálculo de orçamento e correspondência de categorias. |
| Infraestrutura | `SimpleFinance.Infrastructure` implementa a persistência no PostgreSQL com EF Core e pgvector, os agregados em `Reporting/` com Dapper, a sincronização em `Sync/`, os jobs e os adaptadores de serviços externos. A camada `Ai/` concentra provedores, controle de custo, remoção de dados sensíveis, assistente e análises. |
| Cliente web | [`main.tsx`](../frontend/src/main.tsx) inicia a SPA React. `routes/` e `shell/` cuidam da navegação e da interface compartilhada. `features/` agrupa telas e acesso à API via TanStack Query. `lib/apiClient.ts` centraliza HTTP e credenciais. |

Webhooks da Pluggy, sincronizações manuais e jobs agendados convergem em `SyncConnectionUseCase`. O reconciliador mantém contas, investimentos e transações idempotentes por identificador do provedor e usa um lock por conexão. A API consulta essa base para compor os relatórios e alimentar a interface. Jobs também calculam recorrências, snapshots do patrimônio, alertas e recursos opcionais de IA.

Os testes relacionais usam PostgreSQL em memória com pgvector. Como o PGlite multiplexa as conexões em uma sessão, o teste de concorrência do reconciliador usa um lock simulado e sincroniza as duas chamadas explicitamente. Um teste relacional verifica a aquisição e liberação pelo adaptador de locks do PostgreSQL.

## Build e execução

`dotnet build SimpleFinance.sln` compila a API .NET 10 e o projeto xUnit. `npm --prefix frontend ci` instala as dependências do cliente e `npm --prefix frontend run build` gera a SPA em `frontend/dist/`. Para desenvolvimento, `dotnet run --project src/SimpleFinance.Api` inicia a API e `npm --prefix frontend run dev` inicia o Vite. A API em execução normal usa PostgreSQL com pgvector. As instruções de configuração, deploy e [testes](../README.md#testes-automatizados) estão no README.
