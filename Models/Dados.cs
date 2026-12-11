namespace LogPrint.Fretes.Models;

/// <summary>Município do IBGE com coordenadas da sede (Data/municipios.json).</summary>
public sealed record Municipio(int Ibge, string Nome, string Uf, double Lat, double Lon)
{
    public string NomeUf => $"{Nome}/{Uf}";
}

/// <summary>Uma linha da tabela de parceiros: cidade × faixa de veículo (Data/fretes.json).</summary>
public sealed record Cotacao(
    int Ibge,
    string CidadePlanilha,
    int CapacidadeKg,
    string Classe,
    decimal?[] Precos,
    decimal MelhorPreco,
    string TransportadoraRecomendada,
    int NumFornecedores,
    decimal Media,
    string Confiabilidade,
    int? DistanciaKmTabela);

public sealed record BaseFretes(string AtualizadoEm, string Origem, string[] Transportadoras, Cotacao[] Cotacoes);

/// <summary>Faixas de veículo usadas na tabela (menor faixa que comporta o peso).</summary>
public static class Faixas
{
    public static readonly (int CapacidadeKg, string Nome)[] Todas =
    [
        (600, "01 - Leve até 600 kg"),
        (1500, "02 - Leve até 1.500 kg"),
        (3500, "03 - 608 até 3.500 kg"),
        (6000, "04 - Toco até 6.000 kg"),
        (14000, "05 - Truck até 14.000 kg"),
        (27000, "06 - Carreta até 27.000 kg"),
    ];

    public static (int CapacidadeKg, string Nome)? Para(decimal pesoKg)
    {
        foreach (var f in Todas) if (f.CapacidadeKg >= pesoKg) return f;
        return null;
    }
}
