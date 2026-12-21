using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MenuD.Infrastructure.Services;

/// <summary>
/// Web Push sem biblioteca externa: criptografa o aviso para o aparelho (RFC 8291, "aes128gcm") e
/// assina a identificação do servidor (VAPID, RFC 8292). Tudo com a criptografia do próprio .NET.
/// </summary>
public static class WebPushCrypto
{
    private const int RecordSize = 4096;

    /// <summary>Novo par de chaves VAPID (P-256), em base64url: pública (65 bytes) e privada (32 bytes).</summary>
    public static (string PublicKey, string PrivateKey) NewVapidKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        return (Base64Url(UncompressedPoint(p.Q)), Base64Url(p.D!));
    }

    /// <summary>
    /// Corpo da requisição para o serviço de push: cabeçalho (salt, tamanho do registro, chave pública
    /// temporária) + o aviso criptografado com AES-128-GCM.
    /// </summary>
    /// <param name="p256dh">Chave pública do aparelho (base64url, 65 bytes).</param>
    /// <param name="auth">Segredo do aparelho (base64url, 16 bytes).</param>
    public static byte[] Encrypt(byte[] plaintext, string p256dh, string auth)
    {
        var uaPublic = FromBase64Url(p256dh);
        var authSecret = FromBase64Url(auth);
        if (uaPublic.Length != 65 || uaPublic[0] != 0x04) throw new ArgumentException("Chave do aparelho inválida.", nameof(p256dh));

        using var ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var asPublic = UncompressedPoint(ephemeral.ExportParameters(false).Q);
        using var ua = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = Point(uaPublic) });
        var ecdhSecret = ephemeral.DeriveRawSecretAgreement(ua.PublicKey);

        var salt = RandomNumberGenerator.GetBytes(16);
        var (cek, nonce) = DeriveKeys(ecdhSecret, authSecret, uaPublic, asPublic, salt);

        // Um registro só: o aviso + o delimitador 0x02 ("último registro").
        var padded = new byte[plaintext.Length + 1];
        plaintext.CopyTo(padded, 0);
        padded[^1] = 0x02;
        if (padded.Length + 16 > RecordSize - 86) throw new ArgumentException("Aviso grande demais.", nameof(plaintext));

        var cipher = new byte[padded.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16)) aes.Encrypt(nonce, padded, cipher, tag);

        var body = new byte[16 + 4 + 1 + asPublic.Length + cipher.Length + tag.Length];
        var span = body.AsSpan();
        salt.CopyTo(span);
        BinaryPrimitives.WriteUInt32BigEndian(span[16..], RecordSize);
        span[20] = (byte)asPublic.Length;
        asPublic.CopyTo(span[21..]);
        cipher.CopyTo(span[(21 + asPublic.Length)..]);
        tag.CopyTo(span[(21 + asPublic.Length + cipher.Length)..]);
        return body;
    }

    /// <summary>Chave de conteúdo (16 bytes) e nonce (12 bytes), como na RFC 8291, seção 3.4.</summary>
    internal static (byte[] Cek, byte[] Nonce) DeriveKeys(byte[] ecdhSecret, byte[] authSecret, byte[] uaPublic, byte[] asPublic, byte[] salt)
    {
        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), uaPublic, asPublic);
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret, keyInfo);
        var cek = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        return (cek, nonce);
    }

    /// <summary>Cabeçalho Authorization VAPID: "vapid t=JWT, k=chave pública".</summary>
    /// <param name="audience">Origem do serviço de push (ex.: https://fcm.googleapis.com).</param>
    /// <param name="subject">Contato do servidor: "mailto:..." ou "https://...".</param>
    public static string VapidAuthorization(string audience, string subject, string publicKey, string privateKey, DateTimeOffset now)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { typ = "JWT", alg = "ES256" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { aud = audience, exp = now.AddHours(12).ToUnixTimeSeconds(), sub = subject }));
        var unsigned = $"{header}.{claims}";

        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = Point(FromBase64Url(publicKey)),
            D = FromBase64Url(privateKey),
        });
        // ES256 do JWT usa a assinatura no formato r||s (64 bytes), que é o padrão do .NET.
        var signature = key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={unsigned}.{Base64Url(signature)}, k={publicKey}";
    }

    public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var s = text.Trim().Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    internal static byte[] UncompressedPoint(ECPoint q) => Concat([0x04], q.X!, q.Y!);

    internal static ECPoint Point(byte[] uncompressed) =>
        uncompressed.Length == 65 && uncompressed[0] == 0x04
            ? new ECPoint { X = uncompressed[1..33], Y = uncompressed[33..65] }
            : throw new ArgumentException("Chave pública inválida.");

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var offset = 0;
        foreach (var p in parts) { p.CopyTo(result, offset); offset += p.Length; }
        return result;
    }
}
