using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PulsePC;

/// <summary>
/// Пиксельные цифры на табличке планки памяти в стиле «Аркада». В рисунке там было «6400» — теперь частота памяти
/// этого компьютера (МТ/с), тем же шрифтом 5×7 точек (жалоба 29.11.2026: «надпись 6400, а у меня другая»).
/// </summary>
public static class PixelDigits
{
    /// <summary>Частота памяти компьютера, МТ/с (0 — неизвестна: в рисунке остаётся как есть).</summary>
    public static int RamMts { get; set; }

    private const double Cell = 3.2, Row = 2.9, Top = 46, Step = 19.2, RightEdge = 305.6;

    // Строки глифа сверху вниз, по 5 точек: «#» — точка. «6», «4», «0» — как в исходном рисунке.
    private static readonly Dictionary<char, string[]> Font = new()
    {
        ['0'] = new[] { ".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###." },
        ['1'] = new[] { "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###." },
        ['2'] = new[] { ".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####" },
        ['3'] = new[] { "#####", "...#.", "..#..", "...#.", "....#", "#...#", ".###." },
        ['4'] = new[] { "...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#." },
        ['5'] = new[] { "#####", "#....", "####.", "....#", "....#", "#...#", ".###." },
        ['6'] = new[] { "..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###." },
        ['7'] = new[] { "#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..." },
        ['8'] = new[] { ".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###." },
        ['9'] = new[] { ".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.." },
    };

    /// <summary>Контур цифр числа: прямоугольники по рядам точек, правый край — там же, где у «6400».</summary>
    public static string Path(int number)
    {
        string text = number.ToString(CultureInfo.InvariantCulture);
        double x0 = RightEdge - (text.Length * Step - Cell);
        var sb = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            var glyph = Font[text[i]];
            double gx = x0 + i * Step;
            for (int r = 0; r < 7; r++)
            {
                string line = glyph[r];
                for (int c = 0; c < 5;)
                {
                    if (line[c] != '#') { c++; continue; }
                    int start = c;
                    while (c < 5 && line[c] == '#') c++;
                    sb.Append('M').Append(F(gx + start * Cell)).Append(',').Append(F(Top + r * Row))
                      .Append('h').Append(F((c - start) * Cell)).Append('v').Append(F(Row)).Append('h').Append(F(-(c - start) * Cell)).Append('z');
                }
            }
        }
        return sb.ToString();
    }

    /// <summary>Подставить частоту памяти в рисунок «Аркады» (контур «6400» с классом wm). Нет частоты или контура — как есть.</summary>
    public static string Apply(string svg)
    {
        if (svg == null || RamMts < 100 || RamMts > 99999) return svg;
        return Regex.Replace(svg, "d=\"M238\\.4,46h6\\.4[^\"]*\"(?= class=\"wm\")", "d=\"" + Path(RamMts) + "\"");
    }

    private static string F(double v) => Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
}
