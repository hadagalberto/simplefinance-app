# Changelog

## Unreleased

- Documentação revisada para instalação, configuração, rotas HTTP e contribuição. As verificações executam exemplos locais e conferem as rotas documentadas.
- A API explica erros de configuração na inicialização e retorna um código de saída diferente de zero. O runner de testes identifica argumentos inválidos, pré-requisitos ausentes e subprocessos que excedem o limite de tempo. O gerador de ícones aponta arquivos JSON inválidos.
- Conexões bancárias mostram mensagens específicas para credenciais da Pluggy e falhas do provedor. A interface também usa a própria origem quando a URL da API é omitida.
- A verificação em duas etapas informa quando aguardar por novas tentativas.
- Cobertura de regressão ampliada para limites de datas e falhas de integração. Os testes mensais do painel usam uma data fixa.
