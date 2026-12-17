using System.Text;
using SimpleFinance.Infrastructure.Import;

namespace SimpleFinance.UnitTests.Import;

public class StatementParserTests
{
    // OFX 1.x as Brazilian banks export it: SGML headers, no closing tags on leaf elements,
    // Windows-1252 text and a time zone suffix on dates.
    private const string SgmlOfx = """
        OFXHEADER:100
        DATA:OFXSGML
        VERSION:102
        CHARSET:1252

        <OFX>
        <BANKMSGSRSV1><STMTTRNRS><STMTRS>
        <CURDEF>BRL
        <BANKTRANLIST>
        <DTSTART>20261101
        <STMTTRN>
        <TRNTYPE>DEBIT
        <DTPOSTED>20261103120000[-3:BRT]
        <TRNAMT>-52.90
        <FITID>202611030001
        <MEMO>PADARIA SÃO JOÃO
        </STMTTRN>
        <STMTTRN>
        <TRNTYPE>CREDIT
        <DTPOSTED>20261105
        <TRNAMT>3500,00
        <FITID>202611050002
        <NAME>SALARIO
        <MEMO>SALARIO EMPRESA X
        </STMTTRN>
        </BANKTRANLIST>
        <LEDGERBAL>
        <BALAMT>3447.10
        <DTASOF>20261130
        </LEDGERBAL>
        </STMTRS></STMTTRNRS></BANKMSGSRSV1>
        </OFX>
        """;

    [Fact]
    public void Ofx_Sgml_InWindows1252_ReadsLinesBalanceAndCurrency()
    {
        var bytes = Encoding.GetEncoding(1252).GetBytes(SgmlOfx);

        var statement = StatementImportService.Parse(bytes, "extrato.ofx");

        Assert.Equal("BRL", statement.CurrencyCode);
        Assert.Equal(3447.10m, statement.Balance);
        Assert.Collection(statement.Transactions,
            first =>
            {
                Assert.Equal("202611030001", first.ExternalId);
                Assert.Equal(new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc), first.Date);
                Assert.Equal(-52.90m, first.Amount);
                Assert.Equal("PADARIA SÃO JOÃO", first.Description);
            },
            second =>
            {
                Assert.Equal(3500m, second.Amount);
                Assert.Equal("SALARIO EMPRESA X", second.Description);
            });
    }

    [Fact]
    public void Ofx_Xml_WithClosingTags_IsReadToo()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?OFX OFXHEADER="200" VERSION="220"?>
            <OFX><CREDITCARDMSGSRSV1><CCSTMTTRNRS><CCSTMTRS><CURDEF>BRL</CURDEF><BANKTRANLIST>
            <STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20261210</DTPOSTED><TRNAMT>-120.00</TRNAMT><FITID>abc</FITID><NAME>Mercado &amp; Cia</NAME></STMTTRN>
            </BANKTRANLIST><LEDGERBAL><BALAMT>-980.55</BALAMT><DTASOF>20261215</DTASOF></LEDGERBAL></CCSTMTRS></CCSTMTTRNRS></CREDITCARDMSGSRSV1></OFX>
            """;

        var statement = StatementImportService.Parse(Encoding.UTF8.GetBytes(xml), "fatura.ofx");

        var line = Assert.Single(statement.Transactions);
        Assert.Equal("Mercado & Cia", line.Description);
        Assert.Equal(-120m, line.Amount);
        Assert.Equal(-980.55m, statement.Balance);
    }

    [Fact]
    public void Csv_NubankAccountExport_UsesIdentifierAndSignedValues()
    {
        const string csv = """
            Data,Valor,Identificador,Descrição
            01/12/2026,-45.90,6740a1b2-0000-4000-8000-000000000001,Compra no débito - iFood
            02/12/2026,1500.00,6740a1b2-0000-4000-8000-000000000002,Transferência recebida pelo Pix
            """;

        var statement = StatementImportService.Parse(Encoding.UTF8.GetBytes(csv), "NU_2026_12.csv");

        Assert.Null(statement.Balance);
        Assert.Collection(statement.Transactions,
            first =>
            {
                Assert.Equal("6740a1b2-0000-4000-8000-000000000001", first.ExternalId);
                Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), first.Date);
                Assert.Equal(-45.90m, first.Amount);
                Assert.Equal("Compra no débito - iFood", first.Description);
            },
            second => Assert.Equal(1500m, second.Amount));
    }

    [Fact]
    public void Csv_SemicolonsWithTitleBlockBalanceLinesAndDecimalCommas()
    {
        const string csv = """
            Extrato de conta corrente
            Agência 1234 Conta 56789-0

            Data;Lançamento;Valor (R$);Saldo (R$)
            30/11/2026;SALDO ANTERIOR;;1.000,00
            01/12/2026;"PIX ENVIADO; ALUGUEL";-1.200,50;-200,50
            03/12/2026;DEPOSITO;"2.000,00";1.799,50
            linha quebrada;;;
            """;

        var statement = StatementImportService.Parse(Encoding.UTF8.GetBytes(csv), "extrato.csv");

        Assert.Equal(2, statement.Transactions.Count);
        Assert.Equal("PIX ENVIADO; ALUGUEL", statement.Transactions[0].Description);
        Assert.Equal(-1200.50m, statement.Transactions[0].Amount);
        Assert.Equal(2000m, statement.Transactions[1].Amount);
        Assert.Equal(1799.50m, statement.Balance);
        Assert.Equal(2, statement.SkippedLines);
    }

    [Fact]
    public void Csv_SeparateCreditAndDebitColumns_DebitLeavesTheAccount()
    {
        const string csv = """
            Data;Histórico;Entrada;Saída
            2026-12-01;Salário;5000,00;
            2026-12-02;Conta de luz;;210,35
            """;

        var statement = StatementImportService.Parse(Encoding.UTF8.GetBytes(csv), "extrato.csv");

        Assert.Equal([5000m, -210.35m], statement.Transactions.Select(t => t.Amount));
    }

    [Fact]
    public void Csv_WithoutRecognizableColumns_ExplainsWhatIsNeeded()
    {
        var ex = Assert.Throws<StatementFormatException>(() =>
            StatementImportService.Parse(Encoding.UTF8.GetBytes("foo,bar\n1,2\n"), "x.csv"));

        Assert.Equal("csv_columns", ex.Code);
    }

    [Fact]
    public void EmptyFile_IsRejected()
    {
        var ex = Assert.Throws<StatementFormatException>(() => StatementImportService.Parse([], "x.ofx"));
        Assert.Equal("empty_file", ex.Code);
    }

    [Theory]
    [InlineData("R$ -1.234,56", -1234.56)]
    [InlineData("-1234.56", -1234.56)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("(1.234,56)", -1234.56)]
    [InlineData("1.234,56-", -1234.56)]
    [InlineData("1.234", 1234)]
    [InlineData("12,5", 12.5)]
    [InlineData("-R$ 10,00", -10)]
    public void Amounts_InBrazilianAndInternationalFormats(string raw, double expected)
    {
        var statement = StatementImportService.Parse(
            Encoding.UTF8.GetBytes($"data;descricao;valor\n01/12/2026;x;\"{raw}\"\n"), "x.csv");

        Assert.Equal((decimal)expected, Assert.Single(statement.Transactions).Amount);
    }
}
