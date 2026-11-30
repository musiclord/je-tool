using System.Text;

namespace JET.Tests.Infrastructure;

/// <summary>
/// CSV 與 .txt 的測試檔：直接把位元組寫進暫存檔，可以指定編碼與 BOM。
/// 每個測試自己建檔、自己刪檔，測試之間互不影響。
/// </summary>
internal static class TestCsvBuilder
{
    static TestCsvBuilder()
    {
        // 測試端產生 Big5 位元組也需要 CodePages provider。註冊方式和 EncodingDetector 相同，重複註冊不會出錯。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Big5 => Encoding.GetEncoding(950);

    public static Encoding Utf8NoBom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static Encoding Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string WriteFile(string content, Encoding encoding, string extension = ".csv")
    {
        var path = NewPath(extension);
        File.WriteAllText(path, content, encoding);
        return path;
    }

    public static string WriteBytes(byte[] bytes, string extension = ".csv")
    {
        var path = NewPath(extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 暫存檔刪不掉不影響測試結果
        }
    }

    private static string NewPath(string extension)
    {
        return Path.Combine(Path.GetTempPath(), $"jet-csv-{Guid.NewGuid():N}{extension}");
    }
}
