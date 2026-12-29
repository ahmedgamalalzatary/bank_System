using System;
using System.Collections.Generic;
using System.Text;

namespace Bank.Services.Helpers
{
    public static class ReferralHeaderRowDetector
    {
        internal const int MaxScanRows = 30;
        private const double DataDigitFractionThreshold = 0.4;
        private const int MinNonEmptyCellsForData = 2;

        /// <returns>index الصف اللي المفروض يتعامل معاه كهيدر (0-based). لو مقدرناش نحدد صف بيانات واضح، بيرجّع 0 (نفس السلوك القديم).</returns>
        public static int Detect(List<List<string?>> rows)
        {
            var scanLimit = Math.Min(rows.Count, MaxScanRows);

            // Prefer corroborated headers over a single label in a title or preamble.
            var firstLabel = -1;
            var numericFallback = -1;
            for (var i = 0; i < scanLimit; i++)
            {
                var score = ReferralColumnSuggestor.HeaderScore(rows[i]);
                if (score >= 2) return i;
                if (score == 1 && firstLabel < 0) firstLabel = i;

                if (numericFallback < 0 && IsLikelyDataRow(rows[i])) numericFallback = Math.Max(0, i - 1);

                // Don't search past a text-heavy plate record for a later header or numeric row.
                if (i > 0 && score == 0 && rows[i].Any(PlateColumnDetector.LooksLikePlate) &&
                    rows[i].Count(cell => !string.IsNullOrWhiteSpace(cell)) >= MinNonEmptyCellsForData)
                    return firstLabel >= 0 ? firstLabel : Math.Max(0, i - 1);
            }

            return firstLabel >= 0 ? firstLabel : Math.Max(0, numericFallback);
        }

        private static bool IsLikelyDataRow(List<string?> row)
        {
            var nonEmpty = 0;
            var withDigits = 0;

            foreach (var cell in row)
            {
                if (string.IsNullOrWhiteSpace(cell)) continue;
                nonEmpty++;
                if (cell.Any(char.IsDigit)) withDigits++;
            }

            if (nonEmpty < MinNonEmptyCellsForData) return false;

            return (double)withDigits / nonEmpty >= DataDigitFractionThreshold;
        }
    }

}
