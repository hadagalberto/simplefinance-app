# Changelog

## Unreleased

- Finanças pessoais (PF) e da empresa (PJ) separadas: em Contas, cada conta pode ser marcada como Pessoal (PF) ou Empresa (PJ). Com ao menos uma conta PJ, o painel, os relatórios e a lista de transações ganham a escolha Tudo / Pessoal (PF) / Empresa (PJ), lembrada entre as páginas. Investimentos e bens manuais entram só na visão Tudo; histórico de patrimônio, orçamentos e IA continuam sem separação. As rotas de painel, relatórios e transações aceitam `scope=Personal|Business`. A migration nova adiciona a coluna `Scope` em `Accounts` (todas começam como PF).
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
