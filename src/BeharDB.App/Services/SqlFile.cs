using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BeharDB.App.Services;

/// <summary>A SQL script as it is in a file, with what is needed to write it back the same way.</summary>
/// <param name="Encoding">Writes the byte order mark too, if the file had one.</param>
public sealed record SqlFile(string Path, string Text, Encoding Encoding, DateTime LastWriteUtc)
{
    /// <summary>The editor copies its whole text with every key, so a much larger file would make typing slow.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>All of these throw instead of replacing what they cannot read or write.</summary>
    private static readonly Encoding[] WithByteOrderMark =
    [
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
    ];

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>True when the file is not Unicode and was read with the code page of Windows, which is a guess.</summary>
    public bool IsCodePage => Encoding is not (UTF8Encoding or UnicodeEncoding);

    /// <summary>True when another program wrote the file since. A deleted file has nothing to lose.</summary>
    public bool HasChangedOnDisk => File.Exists(Path) && File.GetLastWriteTimeUtc(Path) != LastWriteUtc;

    /// <param name="codePage">For a file that is not Unicode. The one of Windows when null.</param>
    /// <exception cref="InvalidDataException">The file is too large or not text.</exception>
    public static async Task<SqlFile> ReadAsync(string path, Encoding? codePage = null)
    {
        path = System.IO.Path.GetFullPath(path);
        var lastWrite = File.GetLastWriteTimeUtc(path);
        byte[] bytes;
        // Another editor may have the file open for writing.
        await using (var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
        {
            if (stream.Length > MaxBytes)
            {
                throw new InvalidDataException(
                    $"it is larger than {MaxBytes / (1024 * 1024)} MB. To load a backup, right-click a connection and choose Restore.");
            }
            bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes);
        }

        var (text, encoding) = Decode(bytes, codePage);
        if (text.Contains('\0'))
        {
            throw new InvalidDataException("it is not a text file. To load a backup, right-click a connection and choose Restore.");
        }
        return new SqlFile(path, text, encoding, lastWrite);
    }

    /// <summary>
    /// Writes a script and returns the file as it is now. An encoding that lacks some of the characters gives way
    /// to UTF-8, so that none of them turns into a question mark.
    /// </summary>
    public static async Task<SqlFile> WriteAsync(string path, string text, Encoding? encoding = null)
    {
        path = System.IO.Path.GetFullPath(path);
        encoding ??= Utf8;
        byte[] bytes;
        try
        {
            bytes = encoding.GetBytes(text);
        }
        catch (EncoderFallbackException) when (encoding is not (UTF8Encoding or UnicodeEncoding))
        {
            encoding = Utf8;
            bytes = encoding.GetBytes(text);
        }

        // Encoded before the file is opened: text that cannot be written leaves the old file as it was.
        await File.WriteAllBytesAsync(path, [.. encoding.GetPreamble(), .. bytes]);
        return new SqlFile(path, text, encoding, File.GetLastWriteTimeUtc(path));
    }

    private static (string Text, Encoding Encoding) Decode(byte[] bytes, Encoding? codePage)
    {
        try
        {
            if (WithByteOrderMark.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.GetPreamble())) is { } marked)
            {
                int mark = marked.GetPreamble().Length;
                return (marked.GetString(bytes, mark, bytes.Length - mark), marked);
            }

            try
            {
                return (Utf8.GetString(bytes), Utf8);
            }
            catch (DecoderFallbackException)
            {
                codePage ??= WindowsCodePage();
                return (codePage.GetString(bytes), codePage);
            }
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("its text encoding is not recognised. Save it as UTF-8 and try again.");
        }
    }

    private static Encoding WindowsCodePage()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int codePage = Encoding.GetEncoding(0).CodePage;
        // Windows can be set to use UTF-8 here, which the file is not.
        return Encoding.GetEncoding(
            codePage == Encoding.UTF8.CodePage ? 1252 : codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
}
