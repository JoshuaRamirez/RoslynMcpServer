using System.Text;

namespace RoslynMcp.Core.FileSystem;

/// <summary>
/// Chooses the encoding used to write a text file back to disk so the file keeps its original
/// encoding and byte order mark: a file without a BOM is written as UTF-8 without one, and a file
/// with a UTF-8, UTF-16 or UTF-32 BOM is written in that encoding with the same BOM.
/// </summary>
public static class TextFileEncoding
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Returns the encoding to write <paramref name="filePath"/> with, read from the byte order mark
    /// of the file currently on disk. A new file, an empty file, or a file without a BOM gets UTF-8
    /// without a BOM.
    /// </summary>
    /// <param name="filePath">Absolute path of the file about to be written.</param>
    public static Encoding ForOverwrite(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        Span<byte> head = stackalloc byte[4];
        int read;
        try
        {
            if (!File.Exists(filePath))
            {
                return Utf8NoBom;
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        catch (IOException)
        {
            return Utf8NoBom;
        }
        catch (UnauthorizedAccessException)
        {
            return Utf8NoBom;
        }

        return FromByteOrderMark(head[..read]);
    }

    /// <summary>
    /// Writes <paramref name="content"/> to <paramref name="filePath"/>, keeping the encoding and
    /// byte order mark of the file already there (see <see cref="ForOverwrite(string)"/>).
    /// </summary>
    /// <param name="filePath">Absolute path of the file to write.</param>
    /// <param name="content">Text to write.</param>
    public static void WriteAllText(string filePath, string content)
    {
        File.WriteAllText(filePath, content, ForOverwrite(filePath));
    }

    private static Encoding FromByteOrderMark(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 4 && head[0] == 0xFF && head[1] == 0xFE && head[2] == 0x00 && head[3] == 0x00)
        {
            return new UTF32Encoding(bigEndian: false, byteOrderMark: true);
        }

        if (head.Length >= 4 && head[0] == 0x00 && head[1] == 0x00 && head[2] == 0xFE && head[3] == 0xFF)
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        }

        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        }

        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE)
        {
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        }

        if (head.Length >= 2 && head[0] == 0xFE && head[1] == 0xFF)
        {
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        }

        return Utf8NoBom;
    }
}
