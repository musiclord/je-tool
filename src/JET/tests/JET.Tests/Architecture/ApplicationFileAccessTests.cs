using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 檔案的建立、寫入、搬移與刪除都由 Infrastructure 負責，Application 透過 Domain 定義的介面使用。
/// 這裡讀編譯後的指令，列出內層程式呼叫的 <c>System.IO</c> 成員，不在允許清單裡的就算違反分工。
/// async 方法與 lambda 的內容在編譯器產生的巢狀型別裡，所以巢狀型別也一起讀。
/// </summary>
public sealed class ApplicationFileAccessTests
{
    // 組路徑、讀寫記憶體或呼叫端給的串流，以及錯誤的型別。其中會自己開檔或建檔的成員另外列在下面。
    private static readonly string[] AllowedTypes =
    [
        "System.IO.Path",
        "System.IO.Stream",
        "System.IO.MemoryStream",
        "System.IO.TextReader",
        "System.IO.StreamReader",
        "System.IO.IOException",
        "System.IO.FileNotFoundException",
        "System.IO.InvalidDataException",
    ];

    // 匯入前確認使用者選的檔案還在，以及輸出診斷日誌前確認日誌檔在不在。只查詢，不開啟檔案。
    private static readonly string[] AllowedMembers = ["System.IO.File::Exists"];

    // 允許的型別裡會動到磁碟的成員：建立空的暫存檔，以及用路徑開檔的讀取器。
    private static readonly string[] ForbiddenMembers =
        ["System.IO.Path::GetTempFileName", "System.IO.StreamReader::.ctor(System.String)"];

    [Fact]
    public void InnerLayers_NeverCreateWriteMoveOrDeleteFiles()
    {
        using var assembly = AssemblyDefinition.ReadAssembly(ProductSources.ProductionAssembly.Location);

        var violations = new[] { "JET.Domain", "JET.AuditCore", "JET.Application", "JET.Bridge" }
            .SelectMany(layer => FileCallsIn(assembly, layer))
            .Where(call => !IsAllowed(call) && !IsDiagnosticLogReader(call))
            .Select(call => $"{call.Caller} 呼叫 {call.DeclaringType}::{call.Member}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "下列程式直接存取檔案。請改用 Domain 的介面，實作放在 Infrastructure：\n  " + string.Join("\n  ", violations));
    }

    /// <summary>診斷日誌檔由另一個程式持續寫入，輸出時逐行讀取。這個例外只准開啟既有檔案來讀，而且只有這一處。</summary>
    [Fact]
    public void DiagnosticLogReader_OpensTheLogFileForReadingOnly()
    {
        using var assembly = AssemblyDefinition.ReadAssembly(ProductSources.ProductionAssembly.Location);
        Assert.Single(FileCallsIn(assembly, "JET.Application"), IsDiagnosticLogReader);

        var source = ProductSources.Product("Application", "Handlers", "DevLogHandlers.cs");

        var opened = Assert.Single(
            source.Split("new FileStream(").Skip(1).Select(rest => rest[..rest.IndexOf(");", StringComparison.Ordinal)]));
        Assert.Contains("FileMode.Open,", opened, StringComparison.Ordinal);
        Assert.Contains("FileAccess.Read,", opened, StringComparison.Ordinal);
    }

    /// <summary>正向對照：同一個掃描方法要在確實寫檔的類別找到搬移檔案的呼叫，證明它讀得到 async 方法的內容。</summary>
    [Fact]
    public void Scan_FindsFileWritesInsideAsyncMethods()
    {
        using var assembly = AssemblyDefinition.ReadAssembly(ProductSources.ProductionAssembly.Location);
        var calls = FileCallsIn(assembly, "JET.Infrastructure").ToArray();

        foreach (var (writer, member) in new[]
        {
            ("JET.Infrastructure.ProjectWorkFileWriter", "System.IO.File::Move"),
            ("JET.Infrastructure.ProjectLogFileWriter", "System.IO.File::Move"),
            ("JET.Infrastructure.ProjectLogFileWriter", "System.IO.FileStream::.ctor"),
            ("JET.Infrastructure.ProjectLogFileWriter", "System.IO.Directory::CreateDirectory"),
        })
        {
            Assert.Contains(calls, call => call.Caller == writer && $"{call.DeclaringType}::{call.Member}" == member);
        }
    }

    [Theory]
    [InlineData("System.IO.Path", "Combine", "System.String", true)]
    [InlineData("System.IO.StreamReader", ".ctor", "System.IO.Stream", true)]
    [InlineData("System.IO.File", "Exists", "System.String", true)]
    [InlineData("System.IO.Path", "GetTempFileName", "", false)]
    [InlineData("System.IO.StreamReader", ".ctor", "System.String", false)]
    [InlineData("System.IO.File", "ReadAllText", "System.String", false)]
    [InlineData("System.IO.StreamWriter", ".ctor", "System.IO.Stream", false)]
    [InlineData("System.IO.Compression.ZipFile", "ExtractToDirectory", "System.String", false)]
    public void Rule_AllowsOnlyMembersThatLeaveFilesAlone(string type, string member, string firstParameter, bool allowed)
    {
        Assert.Equal(allowed, IsAllowed(new FileCall("JET.Application.Synthetic", type, member, firstParameter)));
    }

    private static bool IsAllowed(FileCall call)
    {
        var member = $"{call.DeclaringType}::{call.Member}";
        return !ForbiddenMembers.Contains(member)
            && !ForbiddenMembers.Contains($"{member}({call.FirstParameter})")
            && (AllowedTypes.Contains(call.DeclaringType) || AllowedMembers.Contains(member));
    }

    private static bool IsDiagnosticLogReader(FileCall call) =>
        call is { Caller: "JET.Application.DevLogExportFileHandler", DeclaringType: "System.IO.FileStream", Member: ".ctor" };

    private static IEnumerable<FileCall> FileCallsIn(AssemblyDefinition assembly, string layerNamespace) =>
        from type in assembly.MainModule.Types
        where type.Namespace == layerNamespace || type.Namespace.StartsWith(layerNamespace + ".", StringComparison.Ordinal)
        from nested in WithNestedTypes(type)
        from method in nested.Methods
        where method.HasBody
        from instruction in method.Body.Instructions
        let target = instruction.Operand as MethodReference
        where target is not null && target.DeclaringType.Namespace.StartsWith("System.IO", StringComparison.Ordinal)
        select new FileCall(type.FullName, target.DeclaringType.GetElementType().FullName, target.Name,
            target.Parameters.Count == 0 ? "" : target.Parameters[0].ParameterType.FullName);

    private static IEnumerable<TypeDefinition> WithNestedTypes(TypeDefinition type) =>
        type.NestedTypes.SelectMany(WithNestedTypes).Prepend(type);

    private sealed record FileCall(string Caller, string DeclaringType, string Member, string FirstParameter);
}
