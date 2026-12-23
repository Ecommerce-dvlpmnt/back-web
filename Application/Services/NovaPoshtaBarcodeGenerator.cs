using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace EcommerceBackend.Application.Services;

/// <summary>
/// Генератор штрихкодів Code 128 (Subset C, стандарт ISO/IEC 15417) для 14-значних ТТН Нової Пошти.
/// Не потребує сторонніх системних шрифтів чи нативних бібліотек — стабільно працює в Linux-контейнерах.
/// </summary>
public static class NovaPoshtaBarcodeGenerator
{
    public const int TtnLength = 14;
    public const int DefaultModuleWidth = 7;
    public const int MinModuleWidth = 4;
    public const int MaxModuleWidth = 12;
    public const int DefaultBarHeight = 250;
    public const int MinBarHeight = 120;
    public const int MaxBarHeight = 400;
    private const int QuietZoneModules = 12; // >= 10 модулів за стандартом ISO/IEC 15417
    private const int StartCodeC = 105;
    private const int StopCode = 106;

    // Стандартна таблиця ширин штрихів/пробілів Code 128 (індекси 0..106, ISO/IEC 15417).
    // Для 0..105 сума = 11 модулів, сума чорних штрихів (парні індекси) завжди парна.
    // Для Stop (106) сума = 13 модулів (7 елементів).
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213", // 0..9
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132", // 10..19
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211", // 20..29
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313", // 30..39
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331", // 40..49
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111", // 50..59
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214", // 60..69
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111", // 70..79
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141", // 80..89
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141", // 90..99
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112"                                // 100..106
    ];

    // Вбудований піксельний шрифт 5x7 для цифр '0'..'9' (нуль залежностей від шрифтів ОС).
    private static readonly byte[][] DigitGlyphs =
    [
        [0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110], // 0
        [0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110], // 1
        [0b01110, 0b10001, 0b00001, 0b00110, 0b01000, 0b10000, 0b11111], // 2
        [0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110], // 3
        [0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010], // 4
        [0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110], // 5
        [0b00110, 0b01000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110], // 6
        [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000], // 7
        [0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110], // 8
        [0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00010, 0b01100], // 9
    ];

    /// <summary>
    /// Очищає пробіли/дефіси та суворо перевіряє, що номер ТТН Нової Пошти складається рівно з 14 ASCII-цифр.
    /// </summary>
    public static bool TryNormalizeTtn(string? rawTtn, out string normalizedTtn, out string error)
    {
        normalizedTtn = string.Empty;

        if (string.IsNullOrWhiteSpace(rawTtn))
        {
            error = "Номер ТТН не може бути порожнім.";
            return false;
        }

        var sb = new StringBuilder(rawTtn.Length);
        foreach (var ch in rawTtn)
        {
            if (ch is ' ' or '\t' or '-')
            {
                continue;
            }

            if (!char.IsAsciiDigit(ch))
            {
                error = "Номер ТТН Нової Пошти має містити лише цифри (пробіли та дефіси допускаються).";
                return false;
            }

            sb.Append(ch);
        }

        if (sb.Length != TtnLength)
        {
            error = $"Номер ТТН Нової Пошти має містити рівно {TtnLength} цифр (отримано {sb.Length}).";
            return false;
        }

        normalizedTtn = sb.ToString();
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Форматує 14-значну ТТН у зручний для читання вигляд: "2045 0123 4567 89".
    /// </summary>
    public static string FormatTtn(string normalizedTtn)
    {
        if (!TryNormalizeTtn(normalizedTtn, out var clean, out var error))
        {
            throw new ArgumentException(error, nameof(normalizedTtn));
        }

        return $"{clean[..4]} {clean[4..8]} {clean[8..12]} {clean[12..14]}";
    }

    /// <summary>
    /// Кодує 14-значну ТТН у послідовність модулів Code 128C (true = чорний штрих, false = білий пробіл).
    /// </summary>
    public static bool[] EncodeCode128C(string normalizedTtn)
    {
        if (!TryNormalizeTtn(normalizedTtn, out var clean, out var error))
        {
            throw new ArgumentException(error, nameof(normalizedTtn));
        }

        var values = new List<int>(10) { StartCodeC };
        var weightedSum = StartCodeC;

        for (var i = 0; i < clean.Length; i += 2)
        {
            var pairValue = (clean[i] - '0') * 10 + (clean[i + 1] - '0');
            var position = (i / 2) + 1;
            values.Add(pairValue);
            weightedSum += pairValue * position;
        }

        var checksum = weightedSum % 103;
        values.Add(checksum);
        values.Add(StopCode);

        var modules = new List<bool>(112);
        foreach (var value in values)
        {
            var pattern = Patterns[value];
            for (var i = 0; i < pattern.Length; i++)
            {
                var isBar = (i % 2) == 0;
                var width = pattern[i] - '0';
                for (var w = 0; w < width; w++)
                {
                    modules.Add(isBar);
                }
            }
        }

        return [.. modules];
    }

    /// <summary>
    /// Рендерить готовий для сканування з екрана телефона непрозорий PNG (чорні штрихи на чисто білому фоні).
    /// </summary>
    public static byte[] RenderPng(
        string normalizedTtn,
        int moduleWidth = DefaultModuleWidth,
        int barHeight = DefaultBarHeight,
        bool includeText = true)
    {
        if (moduleWidth is < MinModuleWidth or > MaxModuleWidth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(moduleWidth),
                $"Ширина модуля має бути в межах від {MinModuleWidth} до {MaxModuleWidth} px.");
        }

        if (barHeight is < MinBarHeight or > MaxBarHeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(barHeight),
                $"Висота штрихкоду має бути в межах від {MinBarHeight} до {MaxBarHeight} px.");
        }

        var modules = EncodeCode128C(normalizedTtn);
        var formattedText = FormatTtn(normalizedTtn);

        var topMargin = Math.Max(28, moduleWidth * 5);
        var bottomMargin = Math.Max(28, moduleWidth * 4);
        var textGap = includeText ? Math.Max(20, moduleWidth * 3) : 0;
        var digitScale = includeText ? Math.Clamp(moduleWidth, 4, 9) : 0;
        var textHeight = includeText ? 7 * digitScale : 0;

        var totalModules = modules.Length + (QuietZoneModules * 2);
        var width = totalModules * moduleWidth;
        var height = topMargin + barHeight + textGap + textHeight + bottomMargin;

        var white = new Rgb24(255, 255, 255);
        var black = new Rgb24(0, 0, 0);

        using var image = new Image<Rgb24>(width, height, white);

        // Малюємо чорні штрихи
        var startX = QuietZoneModules * moduleWidth;
        var barBottomY = topMargin + barHeight;
        for (var i = 0; i < modules.Length; i++)
        {
            if (!modules[i])
            {
                continue;
            }

            var x0 = startX + (i * moduleWidth);
            var x1 = x0 + moduleWidth;
            for (var y = topMargin; y < barBottomY; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    image[x, y] = black;
                }
            }
        }

        // Малюємо номер ТТН під штрихкодом (чітким вбудованим піксельним шрифтом 5x7)
        if (includeText)
        {
            DrawCenteredDigits(image, formattedText, barBottomY + textGap, digitScale, black);
        }

        using var ms = new MemoryStream();
        image.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static void DrawCenteredDigits(Image<Rgb24> image, string text, int topY, int scale, Rgb24 color)
    {
        var charAdvance = 6 * scale; // 5 px гліф + 1 px інтервал
        var spaceAdvance = 4 * scale;

        var totalWidth = 0;
        foreach (var ch in text)
        {
            totalWidth += ch == ' ' ? spaceAdvance : charAdvance;
        }

        // Забираємо зайвий інтервал після останнього символу
        if (text.Length > 0 && text[^1] != ' ')
        {
            totalWidth -= scale;
        }

        // Якщо на мінімальній ширині текст виявиться ширшим за картинку — зменшуємо масштаб
        while (totalWidth > image.Width - 24 && scale > 2)
        {
            scale--;
            charAdvance = 6 * scale;
            spaceAdvance = 4 * scale;
            totalWidth = 0;
            foreach (var ch in text)
            {
                totalWidth += ch == ' ' ? spaceAdvance : charAdvance;
            }
            if (text.Length > 0 && text[^1] != ' ')
            {
                totalWidth -= scale;
            }
        }

        var cursorX = (image.Width - totalWidth) / 2;
        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                cursorX += spaceAdvance;
                continue;
            }

            if (ch is < '0' or > '9')
            {
                continue;
            }

            var glyph = DigitGlyphs[ch - '0'];
            for (var row = 0; row < 7; row++)
            {
                var bits = glyph[row];
                for (var col = 0; col < 5; col++)
                {
                    if ((bits & (1 << (4 - col))) == 0)
                    {
                        continue;
                    }

                    var px0 = cursorX + (col * scale);
                    var py0 = topY + (row * scale);
                    for (var dy = 0; dy < scale; dy++)
                    {
                        var y = py0 + dy;
                        if (y < 0 || y >= image.Height)
                        {
                            continue;
                        }

                        for (var dx = 0; dx < scale; dx++)
                        {
                            var x = px0 + dx;
                            if (x >= 0 && x < image.Width)
                            {
                                image[x, y] = color;
                            }
                        }
                    }
                }
            }

            cursorX += charAdvance;
        }
    }
}
