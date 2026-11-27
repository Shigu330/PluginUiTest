using System.Text.Json;
using System.Text.RegularExpressions;
using PluginUiTest;
using PluginUiTest.Host;

// The pure parts of PluginUiTest (first written as Tensho Assistant's PluginUiTest1032Tests). The whole tool is checked by the CI, which
// runs it on samples/SamplePlugin and checks the three outcomes and the JSON report against docs/report.schema.json.
static void Check(bool value,string message) { if (!value) throw new Exception(message); }
static string Root()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName,"docs","report.schema.json"))) return dir.FullName;
    throw new Exception("repository root not found");
}
static string Read(string file) => File.ReadAllText(Path.Combine(Root(),file)).Replace("\r\n","\n");

var cases = new (string Name,Action Run)[]
{
    ("framework work: by default not kept, its task already complete with the default value; kept and pending only when KeepWork is set (the test tool)",() =>
    {
        var framework = FrameworkProxy.Create();
        var ran = 0;
        try
        {
            FrameworkProxy.KeepWork = false;
            lock (FrameworkProxy.Queued) FrameworkProxy.Queued.Clear();
            var plain = framework.RunOnFrameworkThread(() => { ran++; });
            var typed = framework.RunOnFrameworkThread(() => { ran++; return 7; });
            var tick = framework.RunOnTick(() => { ran++; });
            var run = framework.Run(() => { ran++; });
            Check(plain.IsCompletedSuccessfully && typed.IsCompletedSuccessfully && tick.IsCompletedSuccessfully && run.IsCompletedSuccessfully,"every task already complete");
            Check(typed.Result == 0,"a Task<T> holds the default value");
            Check(plain.Wait(TimeSpan.Zero),"a plugin that waits for it is not held");
            Check(ran == 0,"the work is not run by the stand-in");
            lock (FrameworkProxy.Queued) Check(FrameworkProxy.Queued.Count == 0,"nothing kept: the list does not grow");
            FrameworkProxy.KeepWork = true;
            var kept = framework.RunOnFrameworkThread(() => 7);
            Check(!kept.IsCompleted,"kept: pending until the host runs it");
            FrameworkWork work;
            lock (FrameworkProxy.Queued) { Check(FrameworkProxy.Queued.Count == 1,"kept in Queued"); work = FrameworkProxy.Queued[0]; }
            Check(work.Api == "RunOnFrameworkThread" && work.Result == typeof(int),"the API and the result type");
            work.Done.TrySetResult(work.Work.DynamicInvoke());
            Check(kept.Wait(TimeSpan.FromSeconds(5)) && kept.Result == 7,"completed with what the work returned when the host runs it");
        }
        finally
        {
            FrameworkProxy.KeepWork = false;
            lock (FrameworkProxy.Queued) FrameworkProxy.Queued.Clear();
        }
        Check(Read("src/PluginUiTest/Child.cs").Contains("FrameworkProxy.KeepWork=true;",StringComparison.Ordinal),"the test tool keeps the work it runs");
    }),
    ("the clock of a rewritten copy (HostClock) stands still at the instant given, and is the computer's clock without one",() =>
    {
        var at = new DateTimeOffset(2026,11,27,4,30,0,TimeSpan.FromHours(9));
        try
        {
            HostClock.Fixed = at;
            Check(HostClock.UtcNow == at && HostClock.UtcNow.Offset == TimeSpan.Zero && HostClock.DateTimeUtcNow == at.UtcDateTime
                  && HostClock.DateTimeUtcNow.Kind == DateTimeKind.Utc,"UTC reads the fixed instant");
            Check(HostClock.Now == at && HostClock.DateTimeNow == at.UtcDateTime.ToLocalTime() && HostClock.Today == at.UtcDateTime.ToLocalTime().Date,
                  "local time is the same instant in the computer's time zone");
            Check(HostClock.Provider.GetUtcNow() == at,"TimeProvider.System stands for the same clock");
            HostClock.Fixed = null;
            var now = DateTimeOffset.UtcNow;
            Check(Math.Abs((HostClock.UtcNow - now).TotalSeconds) < 5 && Math.Abs((HostClock.Provider.GetUtcNow() - now).TotalSeconds) < 5,"without an instant, the computer's clock");
        }
        finally { HostClock.Fixed = null; }
        var rewrite = Read("src/PluginUiTest.Host/Rewrite.cs");
        foreach (var call in new[]{"System.DateTime::get_Now","System.DateTime::get_UtcNow","System.DateTime::get_Today","System.DateTimeOffset::get_Now",
                                   "System.DateTimeOffset::get_UtcNow","System.TimeProvider::get_System"})
            Check(rewrite.Contains("[\"" + call + "\"]",StringComparison.Ordinal),"the clock read "+call+" is rewritten");
        Check(rewrite.Contains("module.Assembly.Name.Version=stamp",StringComparison.Ordinal) && rewrite.Contains("+stamp+(clock is null ? \"\" : \"clock\")",StringComparison.Ordinal),
              "the stamp replaces the copy's version, and stamp and clock are part of the folder's name");
    }),
    ("one DLL named by the user, never a folder nor an installed plugin; options parsed, bad ones refused (exit 2)",() =>
    {
        var installed = DalamudPaths.InstalledPlugins(@"C:\Users\X\AppData\Roaming");
        Check(installed == Path.Combine(@"C:\Users\X\AppData\Roaming","XIVLauncher","installedPlugins"),"installedPlugins under XIVLauncher");
        Check(Options.Refusal(@"D:\dev\bin",false,true,installed)!.Contains("is a folder",StringComparison.Ordinal),"a folder is refused");
        Check(Options.Refusal(Path.Combine(installed,"Other","1.0.0.0","Other.dll"),true,false,installed)!.Contains("never loads installed plugins",StringComparison.Ordinal),"an installed plugin is refused");
        Check(Options.UnderInstalledPlugins(@"E:\Games\XIVLauncher\installedPlugins\Other\1.0\Other.dll",installed),"another XIVLauncher's installedPlugins too");
        Check(Options.Refusal(@"D:\dev\bin\Mine.dll",false,false,installed)!.Contains("no such file",StringComparison.Ordinal),"a missing file is refused");
        Check(Options.Refusal(@"D:\dev\bin\Mine.exe",true,false,installed)!.Contains("not a .dll",StringComparison.Ordinal),"not a DLL is refused");
        Check(Options.Refusal(@"D:\dev\bin\Mine.dll",true,false,installed) is null,"the creator's own build is run");
        var (options,error) = Options.Parse(["Mine.dll","--frames=5","--timeout=9","--run-anyway=Main window, constructor","--no-game-data","--out=r.md","--json=r.json"]);
        Check(error is null && options!.Plugin == "Mine.dll" && options.Frames == 5 && options.Timeout == 9 && options.NoGameData && options.Out == "r.md" && options.Json == "r.json","options read");
        Check(options!.RunAnyway.SequenceEqual(["Main window","constructor"]),"run-anyway names trimmed");
        Check(Options.Parse(["--frames=0","Mine.dll"]).Error is { Length:>0 } && Options.Parse(["Mine.dll","--bogus"]).Error is { Length:>0 } && Options.Parse([]).Error is { Length:>0 }
              && Options.Parse(["A.dll","B.dll"]).Error is { Length:>0 },"bad options refused");
        Check(Options.Matches(["Main window"],"window:Main window###MainId","Main window###MainId") && Options.Matches(["*"],"x") && !Options.Matches(["Other"],"Main window"),"run-anyway names a window with or without its ImGui id");
        Check(Options.WithoutId("Tracker###Id") == "Tracker" && Options.WithoutId("###Id") == "" && Options.WithoutId("Plain") == "Plain","ImGui id removed");
        // 0.2.0: ###id names and --run-anyway values (X-125).
        Check(Options.Matches(["###MainId"],"window:Main window###MainId","Main window###MainId") && Options.Matches(["MainId"],"Main window###MainId")
              && Options.Matches(["###MapView"],"###MapView") && Options.Matches(["MapView"],"###MapView") && !Options.Matches(["Map"],"###MapView"),"run-anyway names a window by its ###id, with or without ###");
        Check(Options.Id("Main###main") == "main" && Options.Id("Main##x") is null && Options.Id("###") is null && Options.Id("Plain") is null,"the ###id of a name");
        Check(Options.SplitNames(@"A, B\,C ,,") is ["A","B,C"] && Options.SplitNames("") is [],"commas split names; a backslash keeps one");
        var (repeated,_) = Options.Parse(["Mine.dll","--run-anyway=A","--run-anyway=B,###c"]);
        Check(repeated!.RunAnyway.SequenceEqual(["A","B","###c"]),"--run-anyway repeated adds names");
        Check(Options.RunAnywayName("Main###a",["Main###a","Other###b"]) == "\"Main\"" && Options.RunAnywayName("Tensho###a",["Tensho###a","Tensho###b"]) == "\"###a\""
              && Options.RunAnywayName("###map",["###map"]) == "\"###map\"" && Options.RunAnywayName("Plain",["Plain"]) == "\"Plain\"" && Options.RunAnywayName("A, B",["A, B"]) == "\"A\\, B\"","the hint names a window so that only it matches");
        foreach (var name in new[]{"Main###a","Tensho###b","###map","Plain","A, B"})
            Check(Options.Matches(Options.SplitNames(Options.RunAnywayName(name,[name,"Tensho###z"]).Trim('"')),name),"the hint given for "+name+" designates it");
        Check(Options.ExitDrawn == 0 && Options.ExitFailed == 1 && Options.ExitUsage == 2 && Options.ExitNotCreated == 3,"exit codes 0, 1, 2, 3");
    }),
    ("the report carries the banner first, and its exit code says threw, blocked or crashed (1), not created (3)",() =>
    {
        var report = new RunReport{Plugin=@"D:\dev\Mine.dll"};
        report.Put(new Entry{Key="constructor",Kind="constructor",Name="Plugin constructor",Outcome=Outcome.Drawn});
        report.Put(new Entry{Key="window:A",Kind="window",Name="A",Outcome=Outcome.Drawn,Frames=20,Vertices=100});
        report.Put(new Entry{Key="window:B",Kind="window",Name="B",Outcome=Outcome.Skipped,Where="B.Draw → FFXIVClientStructs: Framework.Instance"});
        report.Put(new Entry{Key="window:C",Kind="window",Name="C",Outcome=Outcome.Hidden});
        Check(report.ExitCode == 0 && report.Summary.StartsWith("PASS",StringComparison.Ordinal),"drawn, hidden and skipped: exit 0");
        var markdown = report.Markdown();
        var lines = markdown.Split('\n');
        Check(lines[0].StartsWith("# Plugin UI test report",StringComparison.Ordinal) && lines[2].Contains(Options.Banner,StringComparison.Ordinal),"title then the banner");
        Check(Options.Banner == "Test tool, not affiliated with the Dalamud team, does not replace Dalamud.","the banner's words");
        Check(markdown.Contains("| Plugin constructor | constructor | created |",StringComparison.Ordinal),"a constructor reads created");
        report.Put(new Entry{Key="window:B",Kind="window",Name="B",Outcome=Outcome.Crashed,Detail="access violation"});
        Check(report.ExitCode == 1 && report.Entries.Count == 4,"a part reported again replaces its line; crashed: exit 1");
        report.Fatal = "constructor threw";report.FatalCode = Options.ExitNotCreated;
        Check(report.ExitCode == 3 && report.Summary.StartsWith("NOT CREATED",StringComparison.Ordinal),"not created: exit 3");
    }),
    ("the JSON report has the shape of docs/report.schema.json (schema version 1)",() =>
    {
        var report = new RunReport{Plugin=@"D:\dev\Mine.dll"};
        report.Facts.Add("Frames per window: 20");
        report.Put(new Entry{Key="constructor",Kind="constructor",Name="Plugin constructor",Outcome=Outcome.Drawn});
        report.Put(new Entry{Key="window:B",Kind="window",Name="B",Outcome=Outcome.Crashed,Detail="access violation",Network=["blocked: GET https://example.com/"]});
        using var json = JsonDocument.Parse(report.Json());
        using var schema = JsonDocument.Parse(Read("docs/report.schema.json"));
        var root = json.RootElement;
        var schemaRoot = schema.RootElement;
        Check(root.GetProperty("schemaVersion").GetInt32() == RunReport.SchemaVersion
              && RunReport.SchemaVersion == schemaRoot.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32(),"schema version");
        Check(root.GetProperty("$schema").GetString() == RunReport.SchemaUrl && RunReport.SchemaUrl == schemaRoot.GetProperty("$id").GetString(),"schema URL");
        var top = schemaRoot.GetProperty("properties").EnumerateObject().Select(p=>p.Name).ToHashSet();
        Check(root.EnumerateObject().All(p=>top.Contains(p.Name)),"no top-level field outside the schema");
        Check(schemaRoot.GetProperty("required").EnumerateArray().All(r=>root.TryGetProperty(r.GetString()!,out _)),"every required top-level field");
        var entryProps = schemaRoot.GetProperty("$defs").GetProperty("entry").GetProperty("properties");
        var outcomes = entryProps.GetProperty("outcome").GetProperty("enum").EnumerateArray().Select(e=>e.GetString()).ToList();
        Check(outcomes.SequenceEqual(Enum.GetNames<Outcome>().Select(n=>n.ToLowerInvariant())),"every outcome in the schema, in order");
        foreach (var entry in root.GetProperty("entries").EnumerateArray())
        {
            Check(entry.EnumerateObject().Select(p=>p.Name).ToHashSet().SetEquals(entryProps.EnumerateObject().Select(p=>p.Name)),"entry fields as the schema says");
            Check(outcomes.Contains(entry.GetProperty("outcome").GetString()),"outcome in lower case");
        }
        Check(root.GetProperty("entries")[0].GetProperty("label").GetString() == "created" && root.GetProperty("entries")[1].GetProperty("outcome").GetString() == "crashed","labels and outcomes");
    }),
    ("game-memory scan: a release only kept for Dispose is not followed; a call to one sealed class's Dispose is not every Dispose; real paths still found",() =>
    {
        var hooks = DalamudPaths.Hooks(Environment.GetEnvironmentVariable("DALAMUD_HOME"),Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var self = typeof(PluginUiTest.Tests.Fixtures.Scope).Assembly.Location;
        using var scan = new MemoryScan(self,Path.GetDirectoryName(self)!,hooks);
        Finding? Of(Type type) => scan.Scan([scan.Definition(type.GetConstructors()[0])!]);
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.KeptForUnload)) is null,"KeptForUnload: nothing (the false positive of Tensho's constructor, NativeMapReplacer.Dispose)");
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.CallsInterface)) is null,"CallsInterface: only the implementations of the interface called");
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.StartReads))?.Path.Contains("Marshal.ReadInt32",StringComparison.Ordinal) == true,"StartReads: the start that runs now is followed");
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.DisposesNow))?.Path.Contains("Reader.Dispose",StringComparison.Ordinal) == true,"DisposesNow: a constructor that disposes calls what it kept");
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.KeptThenCalled)) is not null,"KeptThenCalled: a kept delegate read back to be called is followed");
        Check(Of(typeof(PluginUiTest.Tests.Fixtures.CallsAbstract))?.Path.Contains("ReadingStep.Run",StringComparison.Ordinal) == true,"CallsAbstract: the overrides of an abstract method are followed");
    }),
    ("README in English then French with the banner; GPL v3; sample plugin with three windows; the CI example points at this repository",() =>
    {
        var halves = Read("README.md").Split("\n---\n");
        Check(halves.Length == 2,"README: English, ---, French");
        Check(halves[0].Contains(Options.Banner,StringComparison.Ordinal) && halves[1].Contains("non affilié à l'équipe de Dalamud",StringComparison.Ordinal),"the banner in both halves");
        int Headings(string half) => Regex.Matches(half,@"^#{1,3} ",RegexOptions.Multiline).Count;
        Check(Headings(halves[0]) == Headings(halves[1]) && Headings(halves[0]) >= 8,"same headings in both halves");
        var licence = Read("LICENSE");
        Check(licence.StartsWith("GNU GENERAL PUBLIC LICENSE",StringComparison.Ordinal) && licence.Contains("Version 3, 29 June 2007",StringComparison.Ordinal),"GPL v3");
        var sample = Read("samples/SamplePlugin/Plugin.cs");
        Check(Regex.Matches(sample,@":Window\(""").Count == 3 && sample.Contains("throw new InvalidOperationException",StringComparison.Ordinal)
              && sample.Contains("FFXIVClientStructs",StringComparison.Ordinal) && sample.Contains("new SampleLibrary.LibraryWindow()",StringComparison.Ordinal),"three windows: fine, throws, reads game memory; a fourth from the library beside it");
        Check(Read("samples/SampleLibrary/LibraryWindow.cs").Contains("UiBuilder.IconFont",StringComparison.Ordinal),"the library's window draws with the icon font (blocked before 0.2.0)");
        var example = Read("docs/github-actions-example.yml");
        Check(example.Contains("Shigu330/PluginUiTest",StringComparison.Ordinal) && !example.Contains("Tensho",StringComparison.Ordinal),"the CI example uses this repository");
    }),
};

var failed = 0;
foreach (var (name,run) in cases)
{
    try { run(); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failed++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
}
Console.WriteLine($"{cases.Length - failed}/{cases.Length} passed");
return failed == 0 ? 0 : 1;
