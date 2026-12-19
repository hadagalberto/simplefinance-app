# SimpleFinance

App de finanças pessoais auto-hospedado e de usuário único. Conecta às suas contas bancárias,
cartões e investimentos via **Pluggy (Open Finance Brasil)**, consolida tudo numa visão única e
ajuda a entender os gastos, seguir um orçamento, acompanhar o patrimônio, detectar assinaturas
recorrentes, bater metas e receber alertas. A fonte de verdade é o que os bancos retornam via
Pluggy — não há lançamento manual de transações.

Os requisitos e as decisões de produto estão nos PRDs [do app](docs/PRD-SimpleFinance.md) e
[da IA](docs/PRD-SimpleFinance-IA.md). O mapa da implementação está em [Arquitetura](docs/ARCHITECTURE.md).

## Stack

- **Backend:** .NET 10 (ASP.NET Core), EF Core (domínio/CRUD) + Dapper (relatórios), Hangfire (jobs), PostgreSQL 17 + pgvector.
- **Frontend:** React 19 + Vite + TypeScript, TanStack Query, ApexCharts, react-router 7, Bootstrap 5 (veja [Frontend](#frontend)).
- **Deploy:** Docker Compose, nginx no contêiner web e migrations aplicadas na inicialização da API.

## Primeiros passos

1. Copie [`.env.example`](.env.example) para `.env` na raiz. Defina a senha do PostgreSQL e use
   o mesmo valor em `ConnectionStrings__Default`. Gere segredos distintos para `Jwt__SigningKey`
   (pelo menos 32 bytes em UTF-8) e `Totp__EncryptionKey` (recomendado 32 bytes aleatórios em Base64).
   Guarde a chave TOTP junto ao backup seguro. Ela também protege as chaves de IA gravadas pelo app.
2. Suba os serviços do Compose padrão em segundo plano e habilite o build das imagens. A interface
   fica em `http://localhost:5173`. A API fica em `http://localhost:5080` e informa o estado do
   banco em `/health`. Abra a interface e crie a conta de administrador no primeiro acesso.
3. Preencha `Pluggy__ClientId` e `Pluggy__ClientSecret` para conectar instituições. Configure o
   webhook quando houver uma URL HTTPS pública para `/api/webhooks/pluggy`.

Para o [Compose de produção](docker-compose.prod.yml), deixe `VITE_API_BASE_URL` vazio na
compilação. O nginx do frontend encaminha `/api`, `/health` e `/hangfire` para a API. O
proxy HTTPS da VPS aponta para a porta de loopback 1360. Use `Cors__AllowedOrigin` para indicar
a origem exata do frontend quando a API for publicada numa origem separada. O Compose local
usa a origem padrão `http://localhost:5173` do app.

O Compose usa o `.env` para interpolar os campos dos manifestos. Para personalizar as opções
de IA, Telegram/SMTP ou outras configurações avançadas via ambiente, encaminhe as variáveis
explicitamente ao serviço `api` no deploy. Mantenha o `.env` fora do controle de versão.

## Frontend

O cliente web fica em `frontend/`.

- **Stack:** React 19 + Vite + TypeScript; Bootstrap 5 e react-bootstrap via npm; tema SCSS
  próprio em `frontend/src/styles/` (escuro por padrão, claro disponível na topbar); ApexCharts;
  TanStack Query; react-hook-form + zod; i18n em pt-BR (padrão) e inglês.
- **Ícones:** lucide, empacotados offline via `@iconify/react/offline` a partir de um subconjunto
  versionado (`frontend/src/components/icons/lucide-subset.json`). O lucide tem licença ISC; a
  atribuição fica no bloco `info` do subconjunto. O app nunca chama uma API pública de ícones.
- **Livre de tema comercial:** o frontend não contém código nem assets do kit de template admin
  comercial sobre o qual foi construído no início. Todo componente, folha de estilo e arquivo de
  configuração foi escrito para este projeto.

### Verificador de licença

```bash
node scripts/check-theme-free.mjs --json --similarity-threshold 0.4
```

Compara todos os arquivos em `frontend/` (ignorando `node_modules`, `dist` e `.vite`) com o kit
e reporta três coisas:

- **Arquivos idênticos:** mesmos bytes (sha256), qualquer que seja o nome ou o caminho.
- **Strings do fornecedor:** nomes do fornecedor e do produto do kit em qualquer lugar do frontend.
- **Quase-cópias:** depois de remover comentários, imports e linhas curtas, um arquivo falha
  quando a proporção de unidades compartilhadas com um único arquivo do kit alcança o limite
  (padrão `0.4`, ajustável com `--similarity-threshold`). Arquivos `.json` usam sequências
  ordenadas de cinco linhas. Lockfiles ficam fora da análise de similaridade.

Códigos de saída: `0` limpo, `1` algo encontrado, `2` kit ausente ou erro de uso.

O verificador precisa de uma cópia local do kit comprado em `themes/React/StarterKit/{TS,JS}`.
Essa pasta está no `.gitignore` e nunca é versionada. Sem ela o script sai com `2` de propósito,
para que um clone limpo nunca reporte um falso "passou". Quem não tem o kit não consegue rodá-lo;
os mantenedores rodam antes de cada release.

### Ícones

O subconjunto contém só os ícones que o código usa. Depois de adicionar ou renomear um ícone, rode:

```bash
node scripts/build-icon-subset.mjs
node scripts/build-icon-subset.mjs --check
```

## Testes automatizados

O guia de [contribuição](CONTRIBUTING.md) reúne instalação, build, lint, type check e testes.
A suíte usa dados sintéticos, PGlite com pgvector e Chromium headless.

---

## Camada de IA

O SimpleFinance traz uma camada de IA opcional: categorização de transações assistida por LLM,
um assistente de chat, insights/anomalias/previsão determinísticos e um resumo mensal. **A camada
de IA é totalmente opcional** — o app é 100% funcional com a IA desligada, sem configuração ou
acima do orçamento (degradar com elegância é uma regra fixa, não um caminho de contingência).

### Variáveis de ambiente (só no servidor)

O servidor aceita chaves de API e expressões cron via variáveis de ambiente. As URLs dos
provedores, o modelo de embeddings e a tabela de preços também são configurações do servidor.
O teto de gasto, o limiar de aplicação automática, os modelos de chat e as flags por recurso
ficam em `UserSettings` e são editados em **Configurações → IA**.

Os horários dos jobs recorrentes usam UTC. [Padrão de fuso do Hangfire](https://github.com/HangfireIO/Hangfire/blob/main/src/Hangfire.Core/RecurringJobOptions.cs).

| Variável | Para quê | Observações |
|----------|----------|-------------|
| `Ai__DeepSeekApiKey` | Chave bearer da DeepSeek (chat / completions / raciocínio) | Só no servidor. Nunca gravada no banco, nunca retornada pela API (o endpoint de configurações só informa se a chave *existe*). Sem a chave ⇒ degrada como numa queda (sem IA na nuvem). |
| `Ai__OpenAiApiKey` | Chave bearer da OpenAI (embeddings) | Opcional. |
| `Ai__AnthropicApiKey` | Chave da Anthropic (Claude) — usada quando o modelo começa com `claude-` | Mesmo tratamento acima. Opcional. |
| `Ai__OpenRouterApiKey` | Chave bearer do OpenRouter — usada quando o modelo é um slug `fornecedor/modelo` | Mesmo tratamento acima. Opcional. |
| `Ai__Ollama__BaseUrl` | Raiz do servidor Ollama local, sem `/v1` | Padrão `http://localhost:11434/`. No Compose de desenvolvimento com o perfil `ollama`, use `http://ollama:11434/`. Sem chave. |
| `Ai__OllamaTimeoutSeconds` | Tempo máximo de uma chamada ao Ollama | Padrão `300`. Modelos locais em CPU podem levar minutos. |
| `Ai__EmbeddingCronExpression` | Backstop noturno de embeddings | Padrão `0 3 * * *` (03:00 UTC). |
| `Ai__CategorizationCronExpression` | Backstop noturno de categorização | Padrão `30 3 * * *` (depois dos embeddings). |
| `Ai__AnomalyCronExpression` | Detecção noturna de anomalias | Padrão `0 4 * * *`. |
| `Ai__InsightCronExpression` | Detecção diária de insights + redação | Padrão `30 4 * * *`. |
| `Ai__ForecastCronExpression` | Previsão diária do mês corrente | Padrão `0 5 * * *`. |
| `Ai__MonthlySummaryCronExpression` | Resumo mensal no dia 1 | Padrão `0 5 1 * *`. |
| `Ai__OpenAiEmbeddingModel` | Modelo de embeddings | Padrão `text-embedding-3-small`. O índice atual usa vetores de 1536 dimensões. |
| `Ai__DeepSeek__BaseUrl`, `Ai__OpenAi__BaseUrl`, `Ai__Anthropic__BaseUrl`, `Ai__OpenRouter__BaseUrl` | URLs dos provedores | Padrões em [`appsettings.json`](src/SimpleFinance.Api/appsettings.json). Mantenha a barra final nas URLs da OpenAI e do OpenRouter. |

> O sublinhado duplo (`Ai__DeepSeekApiKey`) é o aninhamento de configuração do ASP.NET — ele
> mapeia para a chave `Ai:DeepSeekApiKey` (`AiOptions`).

Todas as quatro chaves também podem ser definidas em **Configurações → IA**; o valor digitado ali
é guardado criptografado no banco e tem prioridade sobre a variável de ambiente ("Limpar" volta
para a variável de ambiente). A API nunca devolve o valor — só se a chave existe.

A **tabela de preços** em USD por milhão de tokens (`Ai:Pricing`) é indexada pelo nome do modelo
em `appsettings.json`. Aplique mudanças no arquivo ou no ambiente da API e reinicie o serviço.

### Provedores de chat (DeepSeek, Anthropic, OpenRouter, Ollama)

O roteador escolhe o provedor pelo **nome do modelo** digitado em **Configurações → IA**
(`AiChatModel` / `AiSummaryModel`). A tabela mostra exemplos de roteamento. Confirme no
provedor que o modelo está disponível para a sua conta.

| Nome do modelo | Provedor | Exemplo |
|----------------|----------|---------|
| começa com `ollama/` | Ollama local (API compatível com OpenAI), sem chave e sem custo | `ollama/qwen2.5:7b` |
| contém `/` (slug `fornecedor/modelo`) | OpenRouter (API compatível com OpenAI) | `openai/gpt-5` |
| começa com `claude-` | Anthropic (SDK oficial em C#) | `claude-sonnet-5-5` |
| qualquer outro | DeepSeek | `deepseek-chat`, `deepseek-reasoner` |

Os embeddings usam a OpenAI. As chamadas seguem as proteções de redação, orçamento e registro
de uso. Em caso de indisponibilidade, o assistente informa a falha e os jobs que produzem
narrativas podem manter os resultados determinísticos.

> **Custo de modelos sem linha de preço.** Um modelo que não está em `Ai:Pricing` é registrado com
> custo estimado **0** — ou seja, ele **não conta para o teto mensal**. Os modelos Claude
> (`claude-opus-5-5`, `claude-sonnet-5-5`, `claude-haiku-5-5`) já têm linha de preço; para um slug
> do OpenRouter, adicione uma linha com o preço do OpenRouter. Como `:` é o separador de seções da
> configuração do ASP.NET, um slug com `:` (ex.: `...:free`) não pode virar chave de preço.

### IA local com Ollama

Para que nenhum dado saia do seu servidor, rode um modelo local com o [Ollama](https://ollama.com)
e digite o nome dele com o prefixo `ollama/` em **Configurações → IA** (ex.: `ollama/qwen2.5:7b`).
A tela lista os modelos instalados no servidor e avisa quando ele não responde
(`GET /api/ai/ollama/models`).

- **Sem chave e sem custo.** As chamadas ao Ollama não passam pelo teto mensal e ficam registradas
  no uso com custo zero. Com `AiMonthlyBudgetUsd = 0`, a nuvem fica bloqueada e o Ollama continua.
- **Modelo com ferramentas.** O assistente de chat usa chamadas de ferramenta; escolha um modelo
  que as suporte (ex.: família `qwen2.5` ou `llama3.1`). Modelos pequenos podem errar mais.
- **Embeddings continuam na OpenAI.** A busca semântica e o voto por vizinhos da categorização
  usam a OpenAI; sem a chave dela (ou com o teto em 0), esses níveis são pulados e o restante funciona.
- **Desenvolvimento:** `docker compose --profile ollama up -d` sobe um Ollama ao lado da API; depois,
  `docker compose exec ollama ollama pull qwen2.5:7b` baixa o modelo.

### Política de custo ("caro → barato")

A camada foi feita para ficar barata por padrão (teto padrão de **US$ 3,00 / mês**):

- **`deepseek-chat` é o modelo barato padrão** para categorização, assistente e redação de insights/previsão.
- **`deepseek-reasoner` é o padrão do resumo mensal**. O job tenta gerar a narrativa quando ainda não há resumo do mês.
- **Embedding em lote noturno** — as transações são vetorizadas num job em lote fora do horário de pico (≤100 por execução), não a cada requisição.
- **Cache de embeddings** — reprocessar um texto idêntico é acerto de cache (por hash), então não custa nada.
- **Teto mensal** — `AiMonthlyBudgetUsd = 0` desativa as chamadas à nuvem. O guard usa o custo
  estimado registrado no mês UTC e bloqueia novas chamadas ao atingir o teto. Chamadas em
  andamento e modelos sem preço configurado afetam a precisão em relação à fatura do provedor.

### Garantias de privacidade

- **O `PiiRedactor` mascara padrões identificáveis** no texto enviado para um LLM ou
  endpoint de embeddings: CNPJ (14), CPF (11), números de cartão (confirmados por Luhn),
  tokens/UUIDs/hex longos (IDs de item e connect tokens da Pluggy) e sequências soltas de 6+
  dígitos de conta/agência. Os padrões são aplicados numa ordem proposital (CNPJ → CPF → cartão →
  token → genérico) para os mais específicos ganharem.
- **As chaves de API nunca são expostas.** O endpoint de configurações só
  informa se cada chave existe — nunca o valor. Uma chave definida na tela é gravada no banco só
  criptografada (AES); sem ela, vale a variável de ambiente.
- **A IA é totalmente opcional.** Com a IA desligada ou acima do orçamento, o app continua 100%
  funcional — dashboard, orçamentos, relatórios e patrimônio funcionam com zero chamadas à nuvem.

### Ligar / desligar

Todas as flags ficam em `UserSettings` (banco), editadas em **Configurações → IA**:

- `AiEnabled` — chave geral. Com `false`, **nenhum** recurso de IA na nuvem roda, independente das flags por recurso, e a faixa de cards de IA do dashboard some.
- Flags por recurso: `AiCategorizationEnabled`, `AiAssistantEnabled`, `AiInsightsEnabled`, `AiAnomalyEnabled`, `AiForecastEnabled`, `AiMonthlySummaryEnabled`.

Todas começam em `false` — uma instalação nova roda com a IA desligada até você ativar.

### Limiares ajustáveis (mapa)

Todo padrão ajustável está centralizado numa classe nomeada, com um comentário convidando a
recalibrar com dados reais. Os padrões abaixo são razoáveis para um app de finanças pessoal
brasileiro de usuário único; a calibração com dados reais fica com você (ajuste no código e
recompile, ou via `UserSettings` onde indicado).

| Parâmetro | Padrão | Onde | Controla |
|-----------|--------|------|----------|
| `AiAutoApplyThreshold` | `0.85` | `UserSettings` (banco) + limites em `SimpleFinance.Application/Ai/AiSettingsValidator.cs` (`[0,1]`) | Confiança a partir da qual uma categorização da IA é aplicada automaticamente (abaixo disso vira sugestão). |
| `AiMonthlyBudgetUsd` | `3.00` | `UserSettings` (banco) | Teto mensal em USD; `0` desliga todas as chamadas à nuvem. |
| `AiChatModel` / `AiSummaryModel` | `deepseek-chat` / `deepseek-reasoner` | `UserSettings` (banco) | Nome do modelo por recurso (troca só por configuração); o nome também escolhe o provedor (`claude-*` → Anthropic, `fornecedor/modelo` → OpenRouter, resto → DeepSeek). |
| Vizinhos kNN / piso de proximidade | `k = 10` / `sim ≥ 0.80` | `SimpleFinance.Infrastructure/Categorization/AiCategorizationService.cs` (`KnnNeighbors`, `ProximityFloorSim`); pontuação em `KnnCategoryVoter.cs` | Tamanho da votação kNN (nível 3 da categorização) + similaridade de cosseno mínima do vizinho mais próximo para confiar num voto. |
| Cortes do z-score modificado | Alerta `3.5` / Crítico `5.0`, histórico mínimo `6` | `SimpleFinance.Infrastructure/Ai/Insights/AnomalyThresholds.cs`; cálculo em `ZScoreStats.cs` | Cortes robustos de anomalia de Iglewicz–Hoaglin (mediana/MAD). |
| Pisos de anomalia | janela de duplicata `24h` / piso `R$20` / crítico `R$500`; aumento de assinatura `15%`/`50%`; salto de categoria `50%`/`R$200`/base `R$50`; histórico `12 meses` | `SimpleFinance.Infrastructure/Ai/Insights/AnomalyThresholds.cs` | Base contra falsos positivos na detecção de anomalias. |
| Pisos de qualificação de insights | variação de gasto `25%`/`R$50`/base `R$50`, alerta `50%`; risco de orçamento `80%`; tendência `10%`/`3 pts`; aumento de assinatura `15%`/`50%`; novo estabelecimento `R$100`; máx. `5` por execução | `SimpleFinance.Infrastructure/Ai/Insights/InsightThresholds.cs` | Pisos anti-ruído + limite de sinais por execução. |
| Mistura / faixa da previsão | mistura `0.5`, faixa `±1σ`, piso `10%`, histórico `3–6 meses`, base `3 meses`, top `5` fatores | `SimpleFinance.Infrastructure/Ai/Forecast/ForecastThresholds.cs` | Mistura da projeção determinística + largura da faixa de variação. |

## Licença

[MIT](LICENSE).
