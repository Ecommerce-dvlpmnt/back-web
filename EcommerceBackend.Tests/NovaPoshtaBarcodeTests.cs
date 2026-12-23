using System.Security.Claims;
using EcommerceBackend.Application.DTOs.NovaPoshta;
using EcommerceBackend.Application.Interfaces;
using EcommerceBackend.Application.Services;
using EcommerceBackend.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace EcommerceBackend.Tests;

public sealed class NovaPoshtaBarcodeTests
{
    private const string SampleTtn = "20450123456789";

    private static readonly string[] ExpectedPatterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112"
    ];

    [Theory]
    [InlineData("20450123456789", "20450123456789")]
    [InlineData(" 2045 0123 4567 89 ", "20450123456789")]
    [InlineData("2045-0123-4567-89", "20450123456789")]
    [InlineData("5900\t9876 5432 10", "59009876543210")]
    public void TryNormalizeTtn_AcceptsValidFormats(string input, string expected)
    {
        var ok = NovaPoshtaBarcodeGenerator.TryNormalizeTtn(input, out var normalized, out var error);

        Assert.True(ok);
        Assert.Equal(expected, normalized);
        Assert.Empty(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2045012345678")]
    [InlineData("204501234567890")]
    [InlineData("2045012345678A")]
    [InlineData("2045012345678!")]
    [InlineData("ТТН20450123456789")]
    public void TryNormalizeTtn_RejectsInvalidValues(string? input)
    {
        var ok = NovaPoshtaBarcodeGenerator.TryNormalizeTtn(input, out var normalized, out var error);

        Assert.False(ok);
        Assert.Empty(normalized);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void FormatTtn_FormatsWithSpaces()
    {
        Assert.Equal("2045 0123 4567 89", NovaPoshtaBarcodeGenerator.FormatTtn(SampleTtn));
    }

    [Fact]
    public void Code128C_TableMatchesIso15417InvariantsAndRoundTrips()
    {
        // All 106 patterns (0..105) must be unique, length 6, sum 11, and have even bar parity
        var seen = new HashSet<string>();
        for (var i = 0; i <= 105; i++)
        {
            var pat = ExpectedPatterns[i];
            Assert.Equal(6, pat.Length);
            Assert.Equal(11, pat.Sum(c => c - '0'));
            var barSum = (pat[0] - '0') + (pat[2] - '0') + (pat[4] - '0');
            Assert.Equal(0, barSum % 2);
            Assert.True(seen.Add(pat), $"Duplicate pattern at index {i}: {pat}");
        }

        // Encode and decode back to exact 14 digits + verify modulo-103 checksum
        var modules = NovaPoshtaBarcodeGenerator.EncodeCode128C(SampleTtn);
        Assert.Equal(112, modules.Length);

        var runLengths = GetRunLengths(modules);
        Assert.Equal(6 * 9 + 7, runLengths.Count); // Start + 7 data + Check + Stop

        var decodedSymbols = new List<int>();
        for (var i = 0; i < 9; i++)
        {
            var pat = string.Concat(runLengths.Skip(i * 6).Take(6));
            var sym = Array.IndexOf(ExpectedPatterns, pat);
            Assert.InRange(sym, 0, 105);
            decodedSymbols.Add(sym);
        }

        var stopPat = string.Concat(runLengths.Skip(54).Take(7));
        Assert.Equal("2331112", stopPat);
        Assert.Equal(105, decodedSymbols[0]); // Start C

        var expectedChecksum = (105 + decodedSymbols.Skip(1).Take(7).Select((v, idx) => v * (idx + 1)).Sum()) % 103;
        Assert.Equal(expectedChecksum, decodedSymbols[8]);

        var roundTrip = string.Concat(decodedSymbols.Skip(1).Take(7).Select(v => v.ToString("00")));
        Assert.Equal(SampleTtn, roundTrip);
    }

    [Fact]
    public void RenderPng_CreatesOpaqueWhiteBarcodeWithBlackBarsAndQuietZones()
    {
        var withText = NovaPoshtaBarcodeGenerator.RenderPng(SampleTtn, moduleWidth: 7, barHeight: 250, includeText: true);
        var withoutText = NovaPoshtaBarcodeGenerator.RenderPng(SampleTtn, moduleWidth: 7, barHeight: 250, includeText: false);

        // PNG signature
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, withText.Take(8));

        using var imgWith = Image.Load<Rgb24>(withText);
        using var imgWithout = Image.Load<Rgb24>(withoutText);

        // Width = (112 + 24) * 7 = 952 px
        Assert.Equal(952, imgWith.Width);
        Assert.Equal(952, imgWithout.Width);
        Assert.True(imgWith.Height > imgWithout.Height);

        // Quiet zones & corners must be pure white (not transparent/black)
        Assert.Equal(new Rgb24(255, 255, 255), imgWith[0, 0]);
        Assert.Equal(new Rgb24(255, 255, 255), imgWith[imgWith.Width - 1, imgWith.Height - 1]);
        Assert.Equal(new Rgb24(255, 255, 255), imgWith[40, 120]);
        Assert.Equal(new Rgb24(255, 255, 255), imgWith[imgWith.Width - 40, 120]);

        // Inside the barcode area, both pure black bars and pure white spaces must exist
        var hasBlack = false;
        for (var x = 84; x < imgWith.Width - 84; x++)
        {
            if (imgWith[x, 120] == new Rgb24(0, 0, 0))
            {
                hasBlack = true;
                break;
            }
        }
        Assert.True(hasBlack);
    }

    [Fact]
    public void Controller_EnforcesAuthAndValidation()
    {
        var controller = BuildController("test-bot-secret");

        // No auth / no secret -> 401
        Assert.IsType<UnauthorizedResult>(controller.GetBarcode(SampleTtn));

        // Wrong secret -> 401
        Assert.IsType<UnauthorizedResult>(controller.GetBarcode(SampleTtn, botSecret: "wrong"));

        // Invalid TTN with valid secret -> 400
        Assert.IsType<BadRequestObjectResult>(controller.GetBarcode("12345", botSecret: "test-bot-secret"));

        // Out-of-range dimensions -> 400
        Assert.IsType<BadRequestObjectResult>(controller.GetBarcode(SampleTtn, moduleWidth: 2, botSecret: "test-bot-secret"));
        Assert.IsType<BadRequestObjectResult>(controller.GetBarcode(SampleTtn, barHeight: 50, botSecret: "test-bot-secret"));

        // Valid secret + spaced TTN -> 200 image/png
        var okResult = Assert.IsType<FileContentResult>(
            controller.GetBarcode("2045 0123 4567 89", botSecret: "test-bot-secret"));
        Assert.Equal("image/png", okResult.ContentType);
        Assert.Equal(SampleTtn, controller.Response.Headers["X-Ttn-Normalized"].ToString());
        Assert.True(okResult.FileContents.Length > 500);

        // Authenticated Admin JWT role (without X-Bot-Secret) -> 200 image/png
        var adminController = BuildController("test-bot-secret", asAdmin: true);
        var adminResult = Assert.IsType<FileContentResult>(adminController.GetBarcode(SampleTtn));
        Assert.Equal("image/png", adminResult.ContentType);
    }

    private static NovaPoshtaController BuildController(string secret, bool asAdmin = false)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotSecret"] = secret
            })
            .Build();

        var httpContext = new DefaultHttpContext();
        if (asAdmin)
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, "Admin")],
                authenticationType: "Bearer");
            httpContext.User = new ClaimsPrincipal(identity);
        }

        return new NovaPoshtaController(new StubNovaPoshtaClient(), config)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static List<int> GetRunLengths(bool[] modules)
    {
        var runs = new List<int>();
        var current = modules[0];
        var count = 1;
        for (var i = 1; i < modules.Length; i++)
        {
            if (modules[i] == current)
            {
                count++;
            }
            else
            {
                runs.Add(count);
                current = modules[i];
                count = 1;
            }
        }
        runs.Add(count);
        return runs;
    }

    private sealed class StubNovaPoshtaClient : INovaPoshtaClient
    {
        public Task<NovaPoshtaResult<NovaPoshtaCity>> GetCitiesAsync(string search, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<NovaPoshtaResult<NovaPoshtaWarehouse>> GetWarehousesAsync(
            string cityRef,
            string? search = null,
            int? page = null,
            int? limit = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
