namespace EcommerceBackend.Application.Options;

public sealed class MetaCapiOptions
{
    public const string SectionName = "MetaCapi";

    public bool Enabled { get; set; }
    public string PixelId { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string ApiVersion { get; set; } = "v21.0";
    public string? TestEventCode { get; set; }
}
