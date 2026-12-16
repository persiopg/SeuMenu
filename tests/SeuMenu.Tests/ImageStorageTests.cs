using SeuMenu.Infrastructure.Storage;
using SkiaSharp;

namespace SeuMenu.Tests;

public sealed class ImageStorageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "seumenu-img-" + Guid.NewGuid().ToString("N"));
    private readonly LocalImageStorage storage;
    private readonly Guid storeId = Guid.NewGuid();

    public ImageStorageTests() => storage = new LocalImageStorage(new ImageStorageOptions { RootPath = root });

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    private static MemoryStream MakeImage(int width, int height, SKEncodedImageFormat format, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        return new MemoryStream(data.ToArray());
    }

    private (SKCodec Codec, long Bytes) Open(string publicPath)
    {
        var file = Path.Combine(root, publicPath["/uploads/".Length..].Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(file));
        return (SKCodec.Create(file), new FileInfo(file).Length);
    }

    [Fact]
    public async Task Foto_grande_de_produto_vira_webp_reduzido()
    {
        using var input = MakeImage(4000, 3000, SKEncodedImageFormat.Jpeg, SKColors.OrangeRed);

        var path = await storage.SaveAsync(storeId, input, "foto.JPG", ImageKind.Product);

        Assert.EndsWith(".webp", path);
        var (codec, _) = Open(path);
        using (codec)
        {
            Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
            Assert.Equal(1200, codec.Info.Width);
            Assert.Equal(900, codec.Info.Height);
        }
    }

    [Fact]
    public async Task Logo_fica_com_no_maximo_512px_e_mantem_transparencia()
    {
        using var input = MakeImage(1000, 2000, SKEncodedImageFormat.Png, SKColors.Transparent);

        var path = await storage.SaveAsync(storeId, input, "logo.png", ImageKind.Logo);

        var (codec, _) = Open(path);
        using (codec)
        {
            Assert.Equal(256, codec.Info.Width);
            Assert.Equal(512, codec.Info.Height);
            using var bitmap = SKBitmap.Decode(codec);
            Assert.Equal(0, bitmap.GetPixel(10, 10).Alpha);
        }
    }

    [Fact]
    public async Task Imagem_pequena_nao_e_ampliada()
    {
        using var input = MakeImage(300, 200, SKEncodedImageFormat.Png, SKColors.Green);

        var path = await storage.SaveAsync(storeId, input, "p.png", ImageKind.Product);

        var (codec, _) = Open(path);
        using (codec)
        {
            Assert.Equal(300, codec.Info.Width);
            Assert.Equal(200, codec.Info.Height);
        }
    }

    [Fact]
    public async Task Arquivo_que_nao_e_imagem_e_recusado()
    {
        using var input = new MemoryStream("isto não é uma imagem"u8.ToArray());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => storage.SaveAsync(storeId, input, "falso.jpg", ImageKind.Product));
        Assert.Contains("não é uma imagem", ex.Message);
    }

    [Fact]
    public async Task Extensao_nao_suportada_e_recusada()
    {
        using var input = MakeImage(10, 10, SKEncodedImageFormat.Png, SKColors.Blue);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => storage.SaveAsync(storeId, input, "imagem.gif", ImageKind.Product));
    }
}
