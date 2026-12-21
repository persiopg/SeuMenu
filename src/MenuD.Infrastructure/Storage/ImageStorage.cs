using SkiaSharp;

namespace SeuMenu.Infrastructure.Storage;

public class ImageStorageOptions
{
    /// <summary>Pasta física onde as imagens ficam. Relativa ao content root se não for absoluta.</summary>
    public string RootPath { get; set; } = "App_Data/uploads";
    /// <summary>Prefixo da URL pública.</summary>
    public string RequestPath { get; set; } = "/uploads";
    /// <summary>Tamanho máximo do arquivo enviado (antes de otimizar). Fotos de celular passam de 3 MB com facilidade.</summary>
    public long MaxBytes { get; set; } = 15 * 1024 * 1024;
    /// <summary>Maior lado do logo depois de otimizado, em pixels.</summary>
    public int LogoMaxSize { get; set; } = 512;
    /// <summary>Maior lado da foto de produto depois de otimizada, em pixels.</summary>
    public int ProductMaxSize { get; set; } = 1200;
    /// <summary>Qualidade do WebP (0-100).</summary>
    public int Quality { get; set; } = 80;
    /// <summary>Recusa imagens acima disso (em megapixels) antes de decodificar, para não estourar memória.</summary>
    public int MaxMegapixels { get; set; } = 50;

    public string MaxSizeLabel => $"{MaxBytes / (1024 * 1024)} MB";
}

public enum ImageKind { Logo, Product }

public interface IImageStorage
{
    /// <summary>Redimensiona, corrige a rotação, remove metadados, converte para WebP e salva.</summary>
    /// <returns>Caminho público (ex.: /uploads/{storeId}/abc.webp).</returns>
    Task<string> SaveAsync(Guid storeId, Stream content, string fileName, ImageKind kind, CancellationToken ct = default);
    void Delete(string? publicPath);
}

/// <summary>Armazena em disco. Trocável por S3/Azure Blob implementando IImageStorage.</summary>
public class LocalImageStorage(ImageStorageOptions options) : IImageStorage
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    public async Task<string> SaveAsync(Guid storeId, Stream content, string fileName, ImageKind kind, CancellationToken ct = default)
    {
        if (!Allowed.Contains(Path.GetExtension(fileName)))
            throw new InvalidOperationException("Formato não suportado. Use JPG, PNG ou WEBP.");

        // O stream do upload só lê para frente: copia para a memória para poder inspecionar e depois decodificar.
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);

        buffer.Position = 0;
        var webp = Optimize(buffer, kind == ImageKind.Logo ? options.LogoMaxSize : options.ProductMaxSize);

        var dir = Path.Combine(options.RootPath, storeId.ToString("N"));
        Directory.CreateDirectory(dir);
        var name = $"{Guid.CreateVersion7():N}.webp";
        await File.WriteAllBytesAsync(Path.Combine(dir, name), webp, ct);

        return $"{options.RequestPath}/{storeId:N}/{name}";
    }

    /// <summary>
    /// Decodifica, aplica a rotação do EXIF (foto de celular "deitada"), reduz para caber em
    /// <paramref name="maxSize"/> e reencoda em WebP. O encoder não copia metadados, então
    /// dados da câmera e GPS ficam de fora.
    /// </summary>
    private byte[] Optimize(Stream input, int maxSize)
    {
        using var codec = SKCodec.Create(input)
            ?? throw new InvalidOperationException("O arquivo não é uma imagem válida.");
        var (sw, sh) = (codec.Info.Width, codec.Info.Height);
        if ((long)sw * sh > options.MaxMegapixels * 1_000_000L)
            throw new InvalidOperationException("Imagem com resolução grande demais.");

        using var source = SKBitmap.Decode(codec)
            ?? throw new InvalidOperationException("O arquivo não é uma imagem válida.");
        using var sourceImage = SKImage.FromBitmap(source);

        var origin = codec.EncodedOrigin;
        var swapsSides = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        var scale = Math.Min(1.0, (double)maxSize / Math.Max(sw, sh));
        var w = Math.Max(1, (int)Math.Round(sw * scale));
        var h = Math.Max(1, (int)Math.Round(sh * scale));
        var (outW, outH) = swapsSides ? (h, w) : (w, h);

        using var surface = SKSurface.Create(new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("Não foi possível processar a imagem.");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(OrientationMatrix(origin, w, h));
        canvas.DrawImage(sourceImage, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
        canvas.Flush();

        using var result = surface.Snapshot();
        using var data = result.Encode(SKEncodedImageFormat.Webp, options.Quality)
            ?? throw new InvalidOperationException("Não foi possível processar a imagem.");
        return data.ToArray();
    }

    /// <summary>Leva a imagem já reduzida (w×h) para a orientação de exibição indicada pelo EXIF.</summary>
    private static SKMatrix OrientationMatrix(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        // x' = scaleX*x + skewX*y + transX ; y' = skewY*x + scaleY*y + transY
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),     // espelhada
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), // 180°
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),   // de cabeça para baixo espelhada
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),       // transposta
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),     // 90° horário
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), // transversa
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),   // 90° anti-horário
        _ => SKMatrix.Identity,
    };

    public void Delete(string? publicPath)
    {
        if (string.IsNullOrEmpty(publicPath) || !publicPath.StartsWith(options.RequestPath + "/")) return;
        var relative = publicPath[(options.RequestPath.Length + 1)..].Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(options.RootPath, relative));
        if (full.StartsWith(Path.GetFullPath(options.RootPath)) && File.Exists(full)) File.Delete(full);
    }
}
