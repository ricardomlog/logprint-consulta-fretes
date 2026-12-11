namespace LogPrint.Fretes.Services;

public static class Geo
{
    /// <summary>Origem dos fretes: Log&amp;Print Vinhedo.</summary>
    public const double OrigemLat = -23.0302, OrigemLon = -46.9833;
    public const string OrigemNome = "Log&Print Vinhedo";
    public const string OrigemEndereco = "Rua Joana Foresto Storani, 676 – Vinhedo/SP – CEP 13288-169";

    /// <summary>Distância em linha reta (Haversine), em km.</summary>
    public static double DistanciaKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371, rad = Math.PI / 180;
        var x = Math.Sin((lat2 - lat1) * rad / 2);
        var y = Math.Sin((lon2 - lon1) * rad / 2);
        var h = x * x + Math.Cos(lat1 * rad) * Math.Cos(lat2 * rad) * y * y;
        return 2 * R * Math.Asin(Math.Sqrt(h));
    }
}
