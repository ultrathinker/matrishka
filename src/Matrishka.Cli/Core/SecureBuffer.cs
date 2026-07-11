using System.Security.Cryptography;

namespace Matrishka.Core;

/// <summary>
/// Heap-allocated <see cref="byte"/> buffer that zeros its contents on <see cref="Dispose"/>
/// or finalization. Use for any in-memory key / password material.
/// </summary>
/// <remarks>
/// The finalizer is a defence-in-depth fallback if <see cref="Dispose"/> is missed; it does
/// NOT replace explicit disposal — the GC may delay finalization indefinitely.
/// </remarks>
public sealed class SecureBuffer : IDisposable
{
    private byte[] _data;
    private bool _disposed;

    /// <summary>Allocates a fresh zeroed buffer of <paramref name="size"/> bytes.</summary>
    public SecureBuffer(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        _data = new byte[size];
    }

    /// <summary>Allocates a buffer and copies <paramref name="source"/> into it.</summary>
    public SecureBuffer(byte[] source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _data = new byte[source.Length];
        Buffer.BlockCopy(source, 0, _data, 0, source.Length);
    }

    /// <summary>
    /// Copies <paramref name="chars"/> into a UTF-8 secure buffer, then zeros both the temporary
    /// UTF-8 buffer AND the caller's <paramref name="chars"/> array.
    /// </summary>
    public static SecureBuffer FromCharArray(char[] chars)
    {
        ArgumentNullException.ThrowIfNull(chars);
        var buf = System.Text.Encoding.UTF8.GetBytes(chars);
        var sb = new SecureBuffer(buf);
        CryptographicOperations.ZeroMemory(buf);
        Array.Clear(chars, 0, chars.Length);
        return sb;
    }

    /// <summary>Mutable view of the buffer. Throws <see cref="ObjectDisposedException"/> after disposal.</summary>
    public byte[] Data
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _data;
        }
    }

    /// <summary>Buffer length in bytes.</summary>
    public int Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _data.Length;
        }
    }

    /// <summary>Zeros the buffer and releases the reference.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        CryptographicOperations.ZeroMemory(_data);
        _data = [];
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Defence-in-depth finalizer — zeros the buffer if <see cref="Dispose"/> was never called.
    /// Runs on the GC finalizer thread; do NOT rely on it for timely cleanup.
    /// </summary>
    ~SecureBuffer()
    {
        if (_disposed) return;
        try { CryptographicOperations.ZeroMemory(_data); } catch { }
    }
}
