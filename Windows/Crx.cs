using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Brisa;

/// Arquivo .crx: um .zip com um cabeçalho na frente, que traz as assinaturas de quem o publicou.
/// O WebView2 só instala pastas e não vê esse cabeçalho: quem confere a assinatura é o Brisa.
static class Crx
{
    /// O .zip de dentro do arquivo. `storeId` é a extensão pedida à loja: o arquivo precisa estar
    /// assinado pela chave dela. Sem `storeId`, um .zip comum, sem assinatura, também serve.
    public static byte[] Zip(byte[] data, string? storeId)
    {
        if (!data.AsSpan().StartsWith("Cr24"u8))
            return storeId is null ? data : throw new InvalidDataException("A loja não entregou uma extensão assinada.");
        if (data.Length < 12) throw new InvalidDataException("O arquivo está incompleto.");
        // A versão 2, assinada com SHA-1, o próprio Chrome recusa desde 2019.
        if (Number(data, 4) != 3) throw new InvalidDataException("O formato deste .crx é antigo e não é mais seguro.");
        var start = 12L + Number(data, 8);
        if (start >= data.Length) throw new InvalidDataException("O arquivo está incompleto.");

        var zip = data[(int)start..];
        var id = SignerOf(data[12..(int)start], zip);
        if (storeId != null && id != storeId) throw new InvalidDataException("O arquivo baixado é de outra extensão.");
        return zip;
    }

    /// Confere todas as assinaturas e devolve a id da extensão, que é um resumo da chave dela.
    static string SignerOf(byte[] header, byte[] zip)
    {
        const int rsaProof = 2, ecdsaProof = 3, signedData = 10000;
        var fields = Fields(header);
        var signed = fields.Find(f => f.Number == signedData).Data ?? throw Unsigned();
        var id = Fields(signed).Find(f => f.Number == 1).Data ?? throw Unsigned();

        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, signed.Length);
        sum.AppendData("CRX3 SignedData\0"u8);
        sum.AppendData(size);
        sum.AppendData(signed);
        sum.AppendData(zip);
        var hash = sum.GetHashAndReset();

        var isFromOwner = false;
        foreach (var (number, proof) in fields.Where(f => f.Number is rsaProof or ecdsaProof))
        {
            var parts = Fields(proof);
            var key = parts.Find(f => f.Number == 1).Data ?? throw Unsigned();
            var signature = parts.Find(f => f.Number == 2).Data ?? throw Unsigned();
            if (!IsValid(number == rsaProof, key, signature, hash)) throw Unsigned();
            isFromOwner |= SHA256.HashData(key).AsSpan(0, 16).SequenceEqual(id);
        }
        if (!isFromOwner) throw Unsigned();
        // A id escreve cada meio byte com uma letra de "a" a "p".
        return string.Concat(id.Select(b => $"{(char)('a' + (b >> 4))}{(char)('a' + (b & 15))}"));
    }

    static bool IsValid(bool isRsa, byte[] key, byte[] signature, byte[] hash)
    {
        try
        {
            if (isRsa)
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(key, out _);
                return rsa.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out _);
            return ecdsa.VerifyHash(hash, signature, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    static InvalidDataException Unsigned() => new("A assinatura da extensão não confere: o arquivo pode ter sido alterado.");

    static uint Number(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

    /// Os campos de texto ou bytes de uma mensagem Protocol Buffers, o formato do cabeçalho.
    static List<(int Number, byte[] Data)> Fields(byte[] message)
    {
        List<(int, byte[])> fields = [];
        for (var at = 0; at < message.Length;)
        {
            var tag = Varint(message, ref at);
            // Todo campo que interessa aqui tem tamanho (tipo 2); outro tipo não faz parte de um .crx.
            if ((tag & 7) != 2) throw Unsigned();
            var length = Varint(message, ref at);
            if (length > (ulong)(message.Length - at)) throw Unsigned();
            fields.Add(((int)(tag >> 3), message[at..(at + (int)length)]));
            at += (int)length;
        }
        return fields;
    }

    static ulong Varint(byte[] message, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            if (at >= message.Length) break;
            var part = message[at++];
            value |= (ulong)(part & 0x7F) << shift;
            if (part < 0x80) return value;
        }
        throw Unsigned();
    }

    /// Roda ao abrir, só na versão de depuração: para o app se a conferência quebrar.
    [System.Diagnostics.Conditional("DEBUG")]
    public static void Check()
    {
        static byte[] Field(int number, byte[] data)
        {
            List<byte> bytes = [];
            foreach (var part in new[] { (uint)number << 3 | 2, (uint)data.Length })
            {
                var rest = part;
                for (; rest >= 0x80; rest >>= 7) bytes.Add((byte)(rest | 0x80));
                bytes.Add((byte)rest);
            }
            return [.. bytes, .. data];
        }
        static bool Fails(byte[] data, string? id)
        {
            try
            {
                Zip(data, id);
                return false;
            }
            catch (InvalidDataException)
            {
                return true;
            }
        }

        using var rsa = RSA.Create(2048);
        var key = rsa.ExportSubjectPublicKeyInfo();
        var zip = Encoding.ASCII.GetBytes("PK de mentira");
        var signed = Field(1, SHA256.HashData(key)[..16]);
        byte[] content = [.. "CRX3 SignedData\0"u8, .. BitConverter.GetBytes(signed.Length), .. signed, .. zip];
        var signature = rsa.SignData(content, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] header = [.. Field(2, [.. Field(1, key), .. Field(2, signature)]), .. Field(10000, signed)];
        byte[] crx = [.. "Cr24"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(header.Length), .. header, .. zip];
        byte[] changed = [.. crx[..^1], (byte)'!'];

        System.Diagnostics.Debug.Assert(Zip(crx, null).AsSpan().SequenceEqual(zip), "Crx: assinatura certa");
        System.Diagnostics.Debug.Assert(Fails(changed, null), "Crx: conteúdo alterado");
        System.Diagnostics.Debug.Assert(Fails(crx, new string('a', 32)), "Crx: outra extensão");
        System.Diagnostics.Debug.Assert(Fails(zip, new string('a', 32)), "Crx: loja sem assinatura");
        System.Diagnostics.Debug.Assert(Fails(crx[..40], null), "Crx: arquivo cortado");
        System.Diagnostics.Debug.Assert(Zip(zip, null) == zip, "Crx: .zip comum");
    }
}
