using Bank.Services.Helpers;
using System.Text;

public static class ReferralColumnSuggestor
{
    private static readonly string[] PlateAliases = Keys(
        "رقم اللوحة", "اللوحة", "لوحة", "رقم المركبة", "رقم لوحة المركبة", "رقم لوحة", "رقم اللوحة عربي",
        "لوحة عربي", "اللوحة عربي", "اللوحة العربي", "اللوحة بالعربي", "plate", "plate no", "plate num",
        "plate number", "license plate", "plate number in arabic", "plate in arabic", "arabic plate");

    private static readonly string[] ColorAliases = Keys(
        "لون المركبة الأساسي", "اللون الأساسي", "لون المركبة", "لون السيارة", "اللون", "لون",
        "vehicle color", "vehicle colour", "color", "colour", "asset_color");

    private static readonly string[] VehicleTypeAliases = Keys(
        "صانع المركبة", "الماركة", "ماركة", "ماركة السيارة", "ماركة المركبة", "المصنع", "الشركة المصنعة", "العلامة التجارية",
        "manufacturer", "make", "brand", "vehicle make", "asset_manufacturer", "asset_manufacture",
        "asset_manfacture", "نوع السيارة", "نوع المركبة", "vehicle type", "ASTASSETS", "asset type",
        "car", "التصنيف", "type");

    private static readonly string[] ModelAliases = Keys(
        "طراز المركبة", "طراز السيارة", "الطراز", "طراز", "موديل السيارة", "موديل المركبة", "الموديل",
        "موديل", "model", "asset_model", "Car Model", "vehicle model", "Car Type");

    private static readonly HashSet<string> Colors = Vocabulary(CertificateLexicon.Colors,
        "white", "black", "silver", "grey", "gray", "blue", "red", "brown", "gold", "beige", "green", "orange", "yellow");
    private static readonly HashSet<string> Makes = Vocabulary(CertificateLexicon.Makes,
        "هونداي", "ايسوزو", "مرسيدس", "جمس", "فاو", "toyota", "hyundai", "nissan", "kia",
        "honda", "ford", "mazda", "suzuki", "chevrolet", "mitsubishi", "mg", "mercedes", "lexus",
        "gmc", "dodge", "peugeot", "renault", "geely", "changan", "isuzu", "faw");
    private static readonly HashSet<string> Models = Vocabulary(CertificateLexicon.Models,
        "اوبتيما", "سيراتيو", "سيراتو", "سبورتاج", "ريو", "التيما", "corolla", "camry", "yaris",
        "elantra", "accent", "sonata", "hilux", "prado", "sunny", "sentra", "optima", "sportage");
    private static readonly string[] ExcludedHeaders = Keys(
        "نوع التسجيل", "التسجيل", "تسجيل", "نوع اللوحة", "registration type", "registration",
        "سنة الصنع", "سنة التصنيع", "سنة الموديل", "year", "model year", "manufacturing year");
    private static readonly string[] NonVehicleNames = Keys(
        "خاص", "خصوصي", "نقل خاص", "نقل عام", "عام", "أجرة", "حافلة خاصة", "حافلة عامة",
        "private", "public", "commercial", "sedan", "suv", "سيدان", "هاتشباك", "كوبيه");

    internal static int HeaderScore(List<string?> row)
    {
        var plate = false;
        var color = false;
        var make = false;
        var model = false;
        foreach (var cell in row)
        {
            if (string.IsNullOrWhiteSpace(cell)) continue;
            var key = Normalize(cell);
            plate |= PlateAliases.Contains(key);
            color |= ColorAliases.Contains(key);
            make |= VehicleTypeAliases.Contains(key);
            model |= ModelAliases.Contains(key);
        }
        return (plate ? 1 : 0) + (color ? 1 : 0) + (make ? 1 : 0) + (model ? 1 : 0);
    }

    // Upload stores extras by header. Keep the last MODEL under its legacy key and expose
    // earlier duplicates separately so a make and a model can both be selected.
    internal static void ResolveDuplicateHeaders(List<string?> headers)
    {
        var seen = new HashSet<string>();
        var suffix = 1;
        for (var i = headers.Count - 1; i >= 0; i--)
        {
            var header = headers[i]?.Trim();
            if (string.IsNullOrEmpty(header) || seen.Add(header) || !ModelAliases.Contains(Normalize(header))) continue;
            string unique;
            do { unique = $"{header} ({suffix++})"; } while (headers.Contains(unique));
            headers[i] = unique;
        }
    }

    public static (string? ColorHeader, string? VehicleTypeHeader, string? ModelHeader) SuggestDefaults(
        IReadOnlyList<string?> headers, IReadOnlyList<IReadOnlyList<string?>>? sampleRows = null, int? plateColumn = null)
    {
        var keys = headers.Select(Normalize).ToArray();
        var samples = new ColumnSample?[headers.Count];
        ColumnSample Sample(int i) => samples[i] ??= new ColumnSample(sampleRows, i);

        var color = FindAlias(ColorAliases, i => !Sample(i).RejectColor);
        var make = FindAlias(VehicleTypeAliases, i => !Sample(i).RejectMake);
        var model = FindAlias(ModelAliases, i => !Sample(i).RejectModel && (keys[i] != "cartype" || make is not null));

        if (sampleRows is { Count: > 0 })
        {
            color ??= FindByContent(s => s.ColorHits);
            make ??= FindByContent(s => s.MakeHits);
            model ??= FindByContent(s => s.ModelHits);
        }
        return (color, make, model);

        string? FindAlias(string[] aliases, Func<int, bool> valid)
        {
            foreach (var alias in aliases)
            {
                for (var i = 0; i < keys.Length; i++)
                    if (keys[i] == alias && i != plateColumn && valid(i)) return headers[i];
            }
            return null;
        }

        string? FindByContent(Func<ColumnSample, int> countHits)
        {
            string? best = null;
            double bestRatio = 0;
            for (var i = 0; i < keys.Length; i++)
            {
                if (i == plateColumn || keys[i].Length == 0 || PlateAliases.Contains(keys[i]) || ExcludedHeaders.Contains(keys[i]) ||
                    headers[i] == color || headers[i] == make || headers[i] == model) continue;

                var sample = Sample(i);
                var hits = countHits(sample);
                if (hits < 3 || hits < sample.Count * 0.6) continue;
                var ratio = (double)hits / sample.Count;
                if (ratio < bestRatio) continue;
                best = ratio == bestRatio ? null : headers[i];
                bestRatio = ratio;
            }
            return best;
        }
    }

    // Score each needed column once. An alias still wins unless the data contradicts it.
    private sealed class ColumnSample
    {
        public int Count { get; }
        public int ColorHits { get; }
        public int MakeHits { get; }
        public int ModelHits { get; }
        private int OtherHits { get; }
        public bool RejectColor => (OtherHits + MakeHits + ModelHits) * 2 > Count;
        public bool RejectMake => (OtherHits + ColorHits + ModelHits) * 2 > Count;
        public bool RejectModel => (OtherHits + ColorHits + MakeHits) * 2 > Count;

        public ColumnSample(IReadOnlyList<IReadOnlyList<string?>>? rows, int column)
        {
            if (rows == null) return;
            foreach (var row in rows.Take(ExcelSheetReader.MaxSampleRows))
            {
                if (column >= row.Count || string.IsNullOrWhiteSpace(row[column])) continue;
                Count++;
                var value = row[column]!.Trim();
                var key = Normalize(value);
                if (key.All(char.IsDigit) || NonVehicleNames.Contains(key))
                {
                    OtherHits++;
                    continue;
                }

                // Also recognize combined descriptions such as "Toyota Camry" or "NISSAN:SENTRA".
                var separator = value.IndexOfAny([' ', ':', ',', '،', '-']);
                var first = separator > 0 ? Normalize(value[..separator]) : key;
                if (Colors.Contains(key) || Colors.Contains(first)) ColorHits++;
                else if (Makes.Contains(key) || Makes.Contains(first)) MakeHits++;
                else if (Models.Contains(key) || Models.Contains(first)) ModelHits++;
            }
        }
    }

    private static string[] Keys(params string[] aliases) => aliases.Select(Normalize).ToArray();

    private static HashSet<string> Vocabulary(string[] source, params string[] extras) =>
        source.Concat(extras).Where(v => v.Any(char.IsLetter)).Select(Normalize).ToHashSet();

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!char.IsLetterOrDigit(c) || c == 'ـ') continue;
            result.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ک' => 'ك',
                _ => char.ToLowerInvariant(c)
            });
        }
        return result.ToString();
    }
}
