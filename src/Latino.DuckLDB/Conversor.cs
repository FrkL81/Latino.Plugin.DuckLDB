using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;
using Latino.Core.Types;

namespace Latino.DuckLDB;

/// <summary>
/// Conversión exacta entre valores CLR de DuckDB.NET y LatinoObject (SPEC §5):
/// enteros > ±2^53 y DECIMAL de más de 15 dígitos se entregan como cadena,
/// fechas/horas en ISO 8601, INTERVAL como {meses, dias, microsegundos},
/// BLOB en Base64, LIST/ARRAY como lista y STRUCT/MAP como diccionario.
/// </summary>
internal static class Conversor
{
    private const double LimiteEnteroExacto = 9007199254740992d; // 2^53
    private static readonly Int128 LimiteInt128 = (Int128)9007199254740992m;
    private static readonly UInt128 LimiteUInt128 = (UInt128)9007199254740992m;

    internal static LatinoDictionary NuevoDiccionario() =>
        new(new Dictionary<LatinoObject, LatinoObject>(LatinoObjectComparer.Instance), false);

    internal static LatinoDictionary DiccionarioDe(params (string Clave, LatinoObject Valor)[] pares)
    {
        var dic = NuevoDiccionario();
        foreach (var (clave, valor) in pares)
            dic.Pairs[new LatinoString(clave)] = valor;
        return dic;
    }

    internal static bool EsNulo(LatinoObject? valor) => valor is null || ReferenceEquals(valor, LatinoNull.Instance);

    /// <summary>Convierte un valor devuelto por DuckDBDataReader.GetValue al tipo Latino correspondiente.</summary>
    internal static LatinoObject DesdeValor(object? valor, string? tipoColumna = null)
    {
        if (valor is null || valor is DBNull) return LatinoNull.Instance;

        switch (valor)
        {
            case bool b:
                return new LatinoBoolean(b);
            case sbyte sb:
                return new LatinoNumber(sb);
            case byte by:
                return new LatinoNumber(by);
            case short sh:
                return new LatinoNumber(sh);
            case ushort ush:
                return new LatinoNumber(ush);
            case int i:
                return new LatinoNumber(i);
            case uint ui:
                return new LatinoNumber(ui);
            case long l:
                return l >= -9007199254740992L && l <= 9007199254740992L
                    ? new LatinoNumber(l)
                    : new LatinoString(l.ToString(CultureInfo.InvariantCulture));
            case ulong ul:
                return ul <= 9007199254740992UL
                    ? new LatinoNumber(ul)
                    : new LatinoString(ul.ToString(CultureInfo.InvariantCulture));
            case Int128 i128:
                return i128 >= -LimiteInt128 && i128 <= LimiteInt128
                    ? new LatinoNumber((double)i128)
                    : new LatinoString(i128.ToString(CultureInfo.InvariantCulture));
            case UInt128 u128:
                return u128 <= LimiteUInt128
                    ? new LatinoNumber((double)u128)
                    : new LatinoString(u128.ToString(CultureInfo.InvariantCulture));
            case float f:
                return new LatinoNumber(f);
            case double d:
                return new LatinoNumber(d);
            case decimal dec:
                return DecimalSegunTipo(dec, tipoColumna);
            case DuckDB.NET.Native.DuckDBDecimal decNativo:
                return DecimalNativo(decNativo, tipoColumna);
            case string s:
                return new LatinoString(s);
            case Guid g:
                return new LatinoString(g.ToString("D"));
            case byte[] bytes:
                return new LatinoString(Convert.ToBase64String(bytes));
            case DateTime dt:
                return new LatinoString(FormatearFechaHora(dt, tipoColumna));
            case DateTimeOffset dto:
                // TIME WITH TIME ZONE llega como DateTimeOffset con fecha 0001-01-01: se entrega solo la hora con su desfase.
                if (EsTipoHoraConZona(tipoColumna))
                    return new LatinoString(dto.ToString("HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                return new LatinoString(dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
            case DateOnly dOnly:
                return new LatinoString(dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case TimeOnly tOnly:
                return new LatinoString(tOnly.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
            case TimeSpan ts:
                return new LatinoString(FormatearHora(ts));
            case DuckDB.NET.Native.DuckDBInterval intervalo:
                return DiccionarioDe(
                    ("meses", new LatinoNumber(intervalo.Months)),
                    ("dias", new LatinoNumber(intervalo.Days)),
                    ("microsegundos", new LatinoNumber(intervalo.Micros)));
            case DuckDB.NET.Native.DuckDBDateOnly fechaNativa:
                if (fechaNativa.IsInfinity)
                    return new LatinoString(fechaNativa.IsPositiveInfinity ? "infinity" : "-infinity");
                return new LatinoString(fechaNativa.ToDateOnly().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case DuckDB.NET.Native.DuckDBTimeOnly horaNativa:
                return new LatinoString(FormatearHora(TimeSpan.FromTicks(horaNativa.Ticks)));
            case DuckDB.NET.Native.DuckDBTimestamp marcaNativa:
                if (marcaNativa.IsInfinity)
                    return new LatinoString(marcaNativa.IsPositiveInfinity ? "infinity" : "-infinity");
                return new LatinoString(FormatearFechaHora(marcaNativa.ToDateTime(), tipoColumna));
            case DuckDB.NET.Native.DuckDBTimeTz horaConZona:
            {
                TimeSpan desfase = TimeSpan.FromSeconds(horaConZona.Offset);
                string signo = desfase < TimeSpan.Zero ? "-" : "+";
                desfase = desfase.Duration();
                return new LatinoString(FormatearHora(TimeSpan.FromTicks(horaConZona.Time.Ticks)) + signo +
                    string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", (int)desfase.TotalHours, desfase.Minutes));
            }
            case IDictionary dic:
                return DiccionarioDesdeMapa(dic);
            case IEnumerable enumerable:
                return ListaDesdeEnumerable(enumerable);
            default:
                return new LatinoString(Convert.ToString(valor, CultureInfo.InvariantCulture) ?? "");
        }
    }

    /// <summary>
    /// DECIMAL leído como DuckDBDecimal (Int128 + escala): conserva los 38 dígitos exactos.
    /// Hasta 15 dígitos de precisión se entrega como número; por encima, como cadena exacta.
    /// </summary>
    private static LatinoObject DecimalNativo(DuckDB.NET.Native.DuckDBDecimal valor, string? tipoColumna)
    {
        int precision = PrecisionDeTipo(tipoColumna);
        if (precision < 0) precision = valor.Width;
        string texto = FormatearDecimalExacto(valor.Value.ToInt128(), valor.Scale);
        if (precision <= 15)
        {
            decimal convertible = decimal.Parse(texto, NumberStyles.Float, CultureInfo.InvariantCulture);
            return new LatinoNumber((double)convertible);
        }
        return new LatinoString(texto);
    }

    /// <summary>Formatea un entero con signo y escala decimal fija sin perder dígitos ni ceros finales.</summary>
    internal static string FormatearDecimalExacto(Int128 valor, int escala)
    {
        bool negativo = valor < Int128.Zero;
        UInt128 magnitud = negativo ? (UInt128)(-valor) : (UInt128)valor;
        string digitos = magnitud.ToString(CultureInfo.InvariantCulture);
        if (escala <= 0) return (negativo ? "-" : "") + digitos;
        if (digitos.Length <= escala) digitos = new string('0', escala - digitos.Length + 1) + digitos;
        string parteEntera = digitos[..^escala];
        string parteFraccion = digitos[^escala..];
        return (negativo ? "-" : "") + parteEntera + "." + parteFraccion;
    }

    private static bool EsTipoHoraConZona(string? tipoColumna)
    {
        string tipo = (tipoColumna ?? "").Trim().ToUpperInvariant();
        return tipo == "TIMETZ" || tipo.StartsWith("TIME WITH TIME ZONE", StringComparison.Ordinal);
    }

    private static LatinoDictionary DiccionarioDesdeMapa(IDictionary dic)
    {
        var resultado = NuevoDiccionario();
        foreach (DictionaryEntry entrada in dic)
        {
            LatinoObject clave = entrada.Key is string s
                ? new LatinoString(s)
                : DesdeValor(entrada.Key, null);
            resultado.Pairs[clave] = DesdeValor(entrada.Value, null);
        }
        return resultado;
    }

    private static LatinoList ListaDesdeEnumerable(IEnumerable enumerable)
    {
        var elementos = new List<LatinoObject>();
        foreach (object? item in enumerable)
            elementos.Add(DesdeValor(item, null));
        return new LatinoList(elementos);
    }

    /// <summary>DECIMAL: decimal hasta 15 dígitos de precisión; por encima, cadena exacta.</summary>
    internal static LatinoObject DecimalSegunTipo(decimal valor, string? tipoColumna)
    {
        int precision = PrecisionDeTipo(tipoColumna);
        if (precision < 0)
        {
            // Sin metadatos de tipo (p. ej. valor anidado): se decide por los dígitos significativos reales.
            string texto = valor.ToString(CultureInfo.InvariantCulture);
            precision = DigitosSignificativos(texto);
            return precision <= 15 ? new LatinoNumber((double)valor) : new LatinoString(texto);
        }
        return precision <= 15
            ? new LatinoNumber((double)valor)
            : new LatinoString(valor.ToString(CultureInfo.InvariantCulture));
    }

    private static int PrecisionDeTipo(string? tipoColumna)
    {
        if (string.IsNullOrEmpty(tipoColumna)) return -1;
        string tipo = tipoColumna.Trim();
        if (!tipo.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase)) return -1;
        int abre = tipo.IndexOf('(');
        int coma = tipo.IndexOf(',');
        if (abre < 0 || coma < 0) return -1;
        string numero = tipo.Substring(abre + 1, coma - abre - 1).Trim();
        return int.TryParse(numero, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : -1;
    }

    private static int DigitosSignificativos(string texto)
    {
        int cuenta = 0;
        bool inicio = true;
        foreach (char c in texto)
        {
            if (c == '-' || c == '+') continue;
            if (c == '.') { inicio = false; continue; }
            if (inicio && c == '0') continue;
            inicio = false;
            cuenta++;
        }
        return cuenta;
    }

    internal static string FormatearFechaHora(DateTime dt, string? tipoColumna)
    {
        string tipo = (tipoColumna ?? "").ToUpperInvariant();
        if (tipo.StartsWith("DATE") && !tipo.StartsWith("DATETIME")) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (tipo.StartsWith("TIME") && !tipo.StartsWith("TIMESTAMP")) return dt.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        return dt.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
    }

    internal static string FormatearHora(TimeSpan ts)
    {
        string baseHora = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
        long fraccion = ts.Ticks % TimeSpan.TicksPerSecond;
        if (fraccion == 0) return baseHora;
        return baseHora + "." + (fraccion * 10).ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0');
    }

    /// <summary>Convierte un LatinoObject en valor CLR para parámetros de DuckDB.NET.</summary>
    internal static object? AHaciaParametro(LatinoObject? valor)
    {
        if (EsNulo(valor)) return DBNull.Value;
        switch (valor)
        {
            case LatinoBoolean b:
                return b.Value;
            case LatinoNumber n:
                return NumeroAParametro(n.Value);
            case LatinoString s:
                return s.Value;
            case LatinoList l:
                return ListaAParametro(l);
            case LatinoDictionary d:
                return DiccionarioAParametro(d);
            default:
                return valor!.ToString();
        }
    }

    private static object NumeroAParametro(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return d;
        if (Math.Truncate(d) == d && d >= -9.007199254740992E15 && d <= 9.007199254740992E15)
            return (long)d;
        return d;
    }

    private static object ListaAParametro(LatinoList lista)
    {
        var elementos = lista.Elements;
        if (elementos.Count == 0) return Array.Empty<object?>();

        bool todosLogicos = true, todosEnteros = true, todosNumeros = true, todasCadenas = true;
        foreach (var e in elementos)
        {
            if (EsNulo(e)) { todosLogicos = todosEnteros = todosNumeros = todasCadenas = false; continue; }
            if (e is not LatinoBoolean) todosLogicos = false;
            if (e is LatinoNumber n)
            {
                todasCadenas = false;
                if (Math.Truncate(n.Value) != n.Value || n.Value < -9.007199254740992E15 || n.Value > 9.007199254740992E15) todosEnteros = false;
            }
            else { todosNumeros = false; if (e is not LatinoNumber) todosEnteros = false; }
            if (e is not LatinoString) todasCadenas = false;
            if (e is LatinoList || e is LatinoDictionary) { todosNumeros = false; todosEnteros = false; todosLogicos = false; todasCadenas = false; }
        }

        if (todosLogicos) return elementos.Select(e => ((LatinoBoolean)e).Value).ToArray();
        if (todosEnteros && todosNumeros) return elementos.Select(e => (long)((LatinoNumber)e).Value).ToArray();
        if (todosNumeros) return elementos.Select(e => ((LatinoNumber)e).Value).ToArray();
        if (todasCadenas) return elementos.Select(e => ((LatinoString)e).Value).ToArray();

        return elementos.Select(AHaciaParametro).ToArray();
    }

    private static object DiccionarioAParametro(LatinoDictionary dic)
    {
        var resultado = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var par in dic.Pairs)
        {
            string clave = par.Key is LatinoString s ? s.Value : par.Key.ToString();
            resultado[clave] = AHaciaParametro(par.Value);
        }
        return resultado;
    }
}
