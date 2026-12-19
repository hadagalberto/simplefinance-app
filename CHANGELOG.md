# Changelog

## Unreleased

- IA local com Ollama: um modelo com o prefixo `ollama/` (ex.: `ollama/qwen2.5:7b`) em Configurações → IA roda no seu próprio servidor Ollama, sem chave, sem custo e sem que os dados saiam da máquina. Essas chamadas não contam para o teto mensal. A tela de IA lista os modelos instalados e avisa quando o Ollama não responde. Com um modelo local, a categorização segue para o modelo mesmo sem embeddings da OpenAI. Novas variáveis `Ai__Ollama__BaseUrl` e `Ai__OllamaTimeoutSeconds`; o Compose de desenvolvimento ganhou o perfil opcional `ollama`. Sem migration.
- Importação de extratos OFX e CSV para bancos que a Pluggy não cobre. Em Contas, "Importar extrato" cria uma conta manual (corrente ou cartão) e lê OFX 1.x/2.x ou CSV dos formatos usados por bancos brasileiros. Reimportar o mesmo extrato não duplica lançamentos, as regras de categoria valem para eles e o saldo final do arquivo vira o saldo da conta. A migration nova adiciona a coluna `IsManual` em `Accounts`.
- Patrimônio: bens e dívidas fora da Pluggy (imóvel, veículo, empréstimo, financiamento e outros) podem ser cadastrados à mão na tela de Patrimônio Líquido. Os bens somam e as dívidas subtraem do patrimônio, do painel e do histórico diário. A migration nova cria a tabela `ManualAssets` e duas colunas em `NetWorthSnapshots`.
- Datas de transações, metas, recorrências, relatórios e do gráfico de patrimônio não aparecem mais com um dia a menos no fuso do Brasil. A edição de uma meta também volta a mostrar a data-alvo já salva.
- Ao recarregar a página, o menu do usuário volta a mostrar o nome em vez do e-mail: a renovação da sessão agora devolve os dados do usuário.
- A sessão no navegador renova o token de acesso sozinha um minuto antes de ele expirar. Antes, depois de 15 minutos de uso todas as chamadas falhavam até recarregar a página. As abas abertas se revezam na renovação para não invalidar a sessão umas das outras, e uma sessão encerrada em outro lugar volta para a tela de login.
- Documentação revisada para instalação, configuração, rotas HTTP e contribuição. As verificações executam exemplos locais e conferem as rotas documentadas.
- A API explica erros de configuração na inicialização e retorna um código de saída diferente de zero. O runner de testes identifica argumentos inválidos, pré-requisitos ausentes e subprocessos que excedem o limite de tempo. O gerador de ícones aponta arquivos JSON inválidos.
- Conexões bancárias mostram mensagens específicas para credenciais da Pluggy e falhas do provedor. A interface também usa a própria origem quando a URL da API é omitida.
- A verificação em duas etapas informa quando aguardar por novas tentativas.
- Cobertura de regressão ampliada para limites de datas e falhas de integração. Os testes mensais do painel usam uma data fixa.
