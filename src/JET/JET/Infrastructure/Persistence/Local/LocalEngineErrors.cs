using JET.Domain;
using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace JET.Infrastructure;

/// <summary>
/// 把 SQLite 的錯誤轉成 JET 的錯誤碼與訊息，程式裡只有這一處做這件事。只轉這裡列出的 SQLite result code；
/// 認不得的例外不轉，仍由 dispatcher 回 bridge_error。
/// </summary>
public static class LocalEngineErrors
{
    private const int PrimaryResultCodeMask = 0xFF;
    private const int SqlitePermission = 3;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteNoMemory = 7;
    private const int SqliteReadOnly = 8;
    private const int SqliteIoError = 10;
    private const int SqliteCorrupt = 11;
    private const int SqliteFull = 13;
    private const int SqliteCannotOpen = 14;
    private const int SqliteNotADatabase = 26;

    /// <summary>SQLITE_IOERR_NOMEM 是讀寫時配置不到記憶體。它雖然屬於 IOERR，這裡仍當成記憶體不足處理。</summary>
    private const int SqliteIoErrorNoMemory = SqliteIoError | (12 << 8);

    /// <summary>從這個例外一路往 InnerException 找 SQLite 的例外並轉換；找不到或認不得時回 null。</summary>
    public static JetActionException? TryTranslate(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var translated = current switch
            {
                SqliteException sqlite => TranslateSqliteException(sqlite),
                _ => null
            };

            if (translated is not null)
            {
                return translated;
            }
        }

        return null;
    }

    private static JetActionException? TranslateSqliteException(SqliteException exception)
    {
        var codeWithExtension = exception.SqliteExtendedErrorCode != 0
            ? exception.SqliteExtendedErrorCode
            : exception.SqliteErrorCode;
        if (codeWithExtension == SqliteIoErrorNoMemory)
        {
            return DatabaseOutOfMemory();
        }

        return (codeWithExtension & PrimaryResultCodeMask) switch
        {
            SqliteBusy => DatabaseBusy(),
            SqliteLocked => DatabaseLocked(),
            SqliteFull => DatabaseStorageFull(),
            SqliteCorrupt or SqliteNotADatabase => DatabaseCorrupt(),
            // 唯讀包括資料庫檔設成唯讀、放在唯讀的位置，以及共用記憶體檔無法寫入（各種 SQLITE_READONLY 延伸碼）。
            SqliteReadOnly => DatabaseReadOnly(),
            // 沒有權限、無法開檔或讀寫失敗：常見原因是權限不足、磁碟被拔除或網路位置斷線，以及其他程式暫時占用檔案。
            SqlitePermission or SqliteCannotOpen or SqliteIoError => DatabaseUnavailable(),
            SqliteNoMemory => DatabaseOutOfMemory(),
            _ => null
        };
    }

    private static JetActionException DatabaseBusy() => new(
        JetErrorCodes.DatabaseBusy,
        "案件資料庫目前忙碌，另一項寫入尚未完成。請稍候後重試。");

    private static JetActionException DatabaseLocked() => new(
        JetErrorCodes.DatabaseLocked,
        "案件資料庫正被其他程式使用。請先關閉開啟同一案件的其他 JET 視窗，再試一次。");

    private static JetActionException DatabaseStorageFull() => new(
        JetErrorCodes.DatabaseStorageFull,
        "案件所在磁碟的空間不足，資料庫無法繼續寫入。請釋放空間後再試一次。");

    internal static JetActionException DatabaseCorrupt(Exception? innerException = null) => new(
        JetErrorCodes.DatabaseCorrupt,
        "案件資料庫已損壞，無法繼續使用。請從備份還原案件資料夾，或重新建立案件並匯入資料。",
        innerException: innerException);

    // 只包住讀到資料後的欄位轉型與內容解析，不包住開啟連線、讀列或寫入，避免把環境錯誤誤判為內容損壞。
    internal static T ReadStoredValue<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException
            or JsonException or InvalidOperationException or ArgumentException)
        {
            throw DatabaseCorrupt(error);
        }
    }

    internal static int ReadStoredInt32(System.Data.Common.DbDataReader reader, int ordinal) => ReadStoredValue(() =>
        reader.GetValue(ordinal) switch
        {
            long number => checked((int)number),
            int number => number,
            _ => throw new FormatException("Stored integer has an invalid type.")
        });

    internal static JsonDocument ParseStoredObject(string json) => ReadStoredValue(() =>
    {
        var document = JsonDocument.Parse(json);
        try
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new FormatException("Stored row is not a JSON object.");
            // 原始列是欄名對值的物件；只讀欄名和字串，不把每一列重新寫出來檢查。
            foreach (var property in document.RootElement.EnumerateObject())
            {
                _ = property.Name;
                if (property.Value.ValueKind == JsonValueKind.String) _ = property.Value.GetString();
            }
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    });

    // 唯讀時已經開著的連線不會變成可寫，所以下一步是取消唯讀後重新開啟案件；離開案件時 JET 會關閉這些連線。
    private static JetActionException DatabaseReadOnly() => new(
        JetErrorCodes.DatabaseReadOnly,
        "案件資料庫是唯讀的，資料無法寫入。請確認案件資料夾和裡面的檔案不是唯讀，再重新開啟案件。");

    private static JetActionException DatabaseUnavailable() => new(
        JetErrorCodes.DatabaseUnavailable,
        "JET 無法讀寫案件資料庫。請確認案件資料夾所在的磁碟仍然連接，資料夾和裡面的檔案不是唯讀，而且目前的 Windows 帳號可以寫入。"
        + "防毒軟體或雲端同步正在處理這個資料夾時，請等處理完成後再試一次。");

    private static JetActionException DatabaseOutOfMemory() => new(
        JetErrorCodes.DatabaseOutOfMemory,
        "電腦的記憶體不足，此操作未完成。請關閉其他程式後再試一次。");
}
