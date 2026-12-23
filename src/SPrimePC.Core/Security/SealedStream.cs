using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SPrimePC.Core.Security;

/// <summary>
/// Header of a .splock file. It carries the master key wrapped by the recovery key, so the file can be
/// opened with the recovery key even if this PC's app data is lost.
/// </summary>
public sealed class SealedHeader
{
    static readonly byte[] Magic = "SPLOCK01"u8.ToArray();

    public required byte[] Salt { get; init; }
    public required byte[] KeyId { get; init; }
    public required WrappedKey Recovery { get; init; }
    public byte[] Hash { get; private set; } = [];

    public static byte[] IdOf(byte[] masterKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 8, info: "sprimepc-key-id"u8.ToArray());

    public byte[] FileKey(byte[] masterKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, Salt, "sprimepc-file"u8.ToArray());

    public static SealedHeader Write(Stream output, byte[] masterKey, WrappedKey recovery)
    {
        var header = new SealedHeader
        {
            Salt = RandomNumberGenerator.GetBytes(16), KeyId = IdOf(masterKey), Recovery = recovery
        };
        var wrapped = JsonSerializer.SerializeToUtf8Bytes(recovery);
        using var ms = new MemoryStream();
        ms.Write(Magic); ms.Write(header.Salt); ms.Write(header.KeyId);
        ms.Write(BitConverter.GetBytes(wrapped.Length)); ms.Write(wrapped);
        var bytes = ms.ToArray();
        header.Hash = SHA256.HashData(bytes);
        output.Write(bytes);
        return header;
    }

    public static SealedHeader Read(Stream input)
    {
        try
        {
            var fixedPart = new byte[8 + 16 + 8 + 4];
            input.ReadExactly(fixedPart);
            var size = BitConverter.ToInt32(fixedPart, 32);
            if (!fixedPart.AsSpan(0, 8).SequenceEqual(Magic) || size is <= 0 or > 4096)
                throw new InvalidDataException("This is not an SPrimePC locked file.");
            var wrapped = new byte[size];
            input.ReadExactly(wrapped);
            return new SealedHeader
            {
                Salt = fixedPart[8..24], KeyId = fixedPart[24..32],
                Recovery = JsonSerializer.Deserialize<WrappedKey>(wrapped)!,
                Hash = SHA256.HashData([.. fixedPart, .. wrapped])
            };
        }
        catch (Exception e) when (e is EndOfStreamException or JsonException)
        {
            throw new InvalidDataException("This is not an SPrimePC locked file.", e);
        }
    }
}

/// <summary>Shared chunk layout: [last flag 1][length 4][cipher][tag 16], AES-256-GCM, counter nonce.</summary>
abstract class SealedChunks(byte[] key, byte[] headerHash) : Stream
{
    protected const int ChunkSize = 1 << 20;
    protected readonly AesGcm Aes = new(key, 16);
    protected long Index;

    protected byte[] Nonce()
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteInt64LittleEndian(nonce.AsSpan(4), Index);
        return nonce;
    }

    // Binding position and the "last" flag makes reordering and truncation detectable.
    protected byte[] Aad(bool last) => [.. headerHash, last ? (byte)1 : (byte)0];

    protected override void Dispose(bool disposing) { if (disposing) Aes.Dispose(); base.Dispose(disposing); }

    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() { }
}

sealed class SealingStream(Stream output, byte[] key, byte[] headerHash) : SealedChunks(key, headerHash)
{
    readonly byte[] _buffer = new byte[ChunkSize];
    int _used;

    public override bool CanRead => false;
    public override bool CanWrite => true;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> data)
    {
        while (data.Length > 0)
        {
            if (_used == ChunkSize) Emit(false);
            var n = Math.Min(ChunkSize - _used, data.Length);
            data[..n].CopyTo(_buffer.AsSpan(_used));
            _used += n;
            data = data[n..];
        }
    }

    /// <summary>Must be called to finish. A stream that was only disposed is deliberately unreadable.</summary>
    public void Complete() => Emit(true);

    void Emit(bool last)
    {
        var cipher = new byte[_used];
        var tag = new byte[16];
        Aes.Encrypt(Nonce(), _buffer.AsSpan(0, _used), cipher, tag, Aad(last));
        output.WriteByte(last ? (byte)1 : (byte)0);
        output.Write(BitConverter.GetBytes(_used));
        output.Write(cipher);
        output.Write(tag);
        Index++;
        _used = 0;
    }
}

sealed class OpeningStream(Stream input, byte[] key, byte[] headerHash) : SealedChunks(key, headerHash)
{
    byte[] _plain = [];
    int _pos;
    bool _finished;

    public override bool CanRead => true;
    public override bool CanWrite => false;
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> destination)
    {
        while (_pos == _plain.Length)
        {
            if (_finished) return 0;
            Next();
        }
        var n = Math.Min(destination.Length, _plain.Length - _pos);
        _plain.AsSpan(_pos, n).CopyTo(destination);
        _pos += n;
        return n;
    }

    void Next()
    {
        try
        {
            Span<byte> head = stackalloc byte[5];
            input.ReadExactly(head);
            var size = BitConverter.ToInt32(head[1..]);
            if (size is < 0 or > ChunkSize) throw new InvalidDataException("The locked file is damaged.");
            var cipher = new byte[size];
            var tag = new byte[16];
            input.ReadExactly(cipher);
            input.ReadExactly(tag);
            var plain = new byte[size];
            Aes.Decrypt(Nonce(), cipher, tag, plain, Aad(head[0] == 1));
            _plain = plain;
            _pos = 0;
            _finished = head[0] == 1;
            Index++;
        }
        catch (Exception e) when (e is EndOfStreamException or AuthenticationTagMismatchException)
        {
            throw new InvalidDataException("The locked file is damaged or incomplete.", e);
        }
    }
}
