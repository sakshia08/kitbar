// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers;

namespace Kitbar.Core.Agents;

/// <summary>
/// Reads only the bytes appended to a JSONL file since the last call. A trailing line without a newline is left
/// for next time (the writer may still be writing it). Lines are handed out as UTF-8 bytes, never as one big string.
/// </summary>
public static class JsonlTail
{
    /// <summary>Lines longer than this are skipped (huge pasted tool output never carries usage we need).</summary>
    public const int MaxLineBytes = 32 * 1024 * 1024;

    /// <summary>
    /// Calls <paramref name="onLine"/> for each complete line from <paramref name="offset"/> and returns the offset just
    /// after the last newline. Returns -1 when the file is now shorter than <paramref name="offset"/> (rewritten), so the
    /// caller can start over. <paramref name="mightMatter"/> filters lines before they are copied.
    /// </summary>
    public static long Read(string path, long offset, Func<ReadOnlySpan<byte>, bool> mightMatter, Action<ReadOnlyMemory<byte>> onLine)
    {
        using var fs = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0, Options = FileOptions.SequentialScan,
        });
        long length = fs.Length;
        if (length < offset) return -1;
        if (length == offset) return offset;
        fs.Seek(offset, SeekOrigin.Begin);

        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        var line = new ArrayBufferWriter<byte>(4096);
        bool skipping = false;
        long position = offset, lineEnd = offset;
        try
        {
            while (position < length)
            {
                int want = (int)Math.Min(buffer.Length, length - position);
                int read = fs.Read(buffer, 0, want);
                if (read <= 0) break;
                var span = buffer.AsSpan(0, read);
                int start = 0;
                while (start < span.Length)
                {
                    int nl = span[start..].IndexOf((byte)'\n');
                    var piece = nl < 0 ? span[start..] : span.Slice(start, nl);
                    if (!skipping)
                    {
                        if (line.WrittenCount + piece.Length > MaxLineBytes) { skipping = true; line.Clear(); }
                        else line.Write(piece);
                    }
                    if (nl < 0) break;

                    if (!skipping)
                    {
                        var bytes = line.WrittenMemory;
                        if (bytes.Length > 0 && bytes.Span[^1] == (byte)'\r') bytes = bytes[..^1];
                        if (bytes.Length > 0 && mightMatter(bytes.Span)) onLine(bytes);
                    }
                    line.Clear();
                    skipping = false;
                    start += nl + 1;
                    lineEnd = position + start;
                }
                position += read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return lineEnd;
    }
}
