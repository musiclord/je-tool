namespace JET.Domain;

/// <summary>欄位配對相關的錯誤句。同一種情況全程式只用這一句。</summary>
public static class MappingMessages
{
    /// <summary>還沒確認 GL 欄位配對，就執行需要 GL 配對的作業，例如資料驗證、篩選預覽、傳票清單與報告匯出。</summary>
    public const string GlNotConfirmed = "尚未確認 GL 欄位配對，請先到「欄位配對」按「確認配對」。";

    /// <summary>還沒確認 TB 欄位配對，就執行需要 TB 配對的作業，例如逐科目比對能執行時匯出工作底稿。</summary>
    public const string TbNotConfirmed = "尚未確認 TB 欄位配對，請先到「欄位配對」按「確認配對」。";
}
