using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Controls;
using MaaWpfGui.Main;
using MaaWpfGui.ViewModels.UI;
using Newtonsoft.Json.Linq;
using MaaWpfGui.Models;
using MaaWpfGui.Models.AsstTasks;
using Season = MaaWpfGui.Configuration.Single.Settings.StrongholdProtocolSeason;
using Mode = MaaWpfGui.Utilities.ValueType.LocalizedEntry<string>;

namespace Maybe;

public static class Bridge
{
    delegate string ChooseProfile(ref string mode);
    sealed class Hooks
    {
        public Action<UserControl>? Attach;
        public Action<UserControl>? AttachBox;
        public Func<bool?>? QueueBox;
        public Action<JObject,int>? ReadBox;
        public Func<AsstProxy, AsstProxy.TaskType, AsstBaseTask, (bool?, IEnumerable<int>)>? Append;
        public Func<AsstSubTaskMsg?, bool>? Owns;
        public Func<Mode[], Mode[]>? Modes;
        public Func<string, bool>? IsBadge;
        public Func<string, string, string>? Hint;
        public ChooseProfile? Profile;
    }
    static readonly List<Action<UserControl>> Panels = [];
    static readonly Hooks Active = new();
    sealed record Simulation(Mode Entry, Func<string,string,string> Hint,
        Func<AsstProxy,Season,bool> Start, Action Reset);
    static readonly Dictionary<string,Simulation> Simulations = new(StringComparer.Ordinal);
    static Simulation? previous;

    static Bridge()
    {
        try
        {
            var root = Path.Combine(AppContext.BaseDirectory, "maamaybeuseless");
            if (!Directory.Exists(root) || Linked(root)) return;
            var host = typeof(AsstProxy).Assembly.GetName().Version!.ToString(3);
            RuntimeStamp? runtime = null;
            var shared = Path.Combine(root, RuntimeStamp.Folder);
            if (!Directory.Exists(shared)) return;
            {
                var stamp = Path.Combine(shared, "install.json");
                if (Linked(shared) || Linked(stamp) || new FileInfo(stamp).Length > 4096) return;
                runtime = JsonSerializer.Deserialize<RuntimeStamp>(File.ReadAllBytes(stamp));
                bool Matches(string name, string hash)
                {
                    var path = Path.Combine(AppContext.BaseDirectory, name);
                    if (Linked(path)) return false;
                    using var input = File.OpenRead(path);
                    return Convert.ToHexString(SHA256.HashData(input)) == hash;
                }
                if (runtime?.HostVersion != host || runtime.Api != Extension.Current ||
                    !Matches("MAA.dll", runtime.Gui) || !Matches("MaaCore.dll", runtime.Core)) return;
            }
            var registrations = new List<Extension>();
            foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
            {
                try
                {
                    var id = Path.GetFileName(dir);
                    if (id.Length is 0 or > 48 || !char.IsAsciiLetterLower(id[0]) ||
                        id.StartsWith("transaction-") || id.StartsWith("preserved-") ||
                        !id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-') || Linked(dir)) continue;
                    var marker = Path.Combine(dir, "install.json");
                    if (!File.Exists(marker) || Linked(marker) || new FileInfo(marker).Length > 4096) continue;
                    var r = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(marker));
                    if (r?.Plugin != id || r.HostVersion != host || r.Extension is not {} ext ||
                        !ext.Valid() || registrations.Any(p => ext.Conflict(p) != null)) continue;
                    var path = dir;
                    foreach (var part in Extension.Module(host).Split('/'))
                        if (Linked(path = Path.Combine(path, part))) throw new IOException("Linked module");
                    if (!runtime.Supports(ext, r.Runtime)) continue;
                    if (new FileInfo(path).Length > 16777216) continue;
                    var bytes = File.ReadAllBytes(path);
                    if (Convert.ToHexString(SHA256.HashData(bytes)) != r.ModuleHash) continue;
                    using var stream = new MemoryStream(bytes);
                    var assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
                    if (assembly.GetName().Name != ext.Assembly) continue;
                    var entry = assembly.GetType("MaybeExtension.Plugin", true)!;
                    T Bind<T>(string name) where T : Delegate =>
                        entry.GetMethod(name, BindingFlags.Static | BindingFlags.Public)!.CreateDelegate<T>();
                    var h = new Hooks();
                    Simulation? simulation = null;
                    foreach (var key in ext.Slots)
                        switch (key)
                        {
                            case Extension.Panel: h.Attach = Bind<Action<UserControl>>("Attach"); break;
                            case Extension.Submit:
                                h.Append = Bind<Func<AsstProxy, AsstProxy.TaskType, AsstBaseTask, (bool?, IEnumerable<int>)>>("Append"); break;
                            case Extension.Progress: h.Owns = Bind<Func<AsstSubTaskMsg?, bool>>("Owns"); break;
                            case Extension.OperBox:
                                h.AttachBox = Bind<Action<UserControl>>("AttachBox");
                                h.QueueBox = Bind<Func<bool?>>("QueueBox");
                                h.ReadBox = Bind<Action<JObject,int>>("ReadBox");
                                break;
                            case Extension.Modes when ext.Mode != null:
                                var entryMode = Bind<Func<Mode>>("Entry")();
                                if (entryMode.Value != ext.Mode) throw new InvalidDataException("Mode mismatch");
                                simulation = new(entryMode, Bind<Func<string,string,string>>("Hint"),
                                    Bind<Func<AsstProxy,Season,bool>>("Start"), Bind<Action>("Reset"));
                                break;
                            case Extension.Modes:
                                h.Modes = Bind<Func<Mode[], Mode[]>>("Modes");
                                h.IsBadge = Bind<Func<string, bool>>("IsBadge");
                                h.Hint = Bind<Func<string, string, string>>("Hint");
                                h.Profile = Bind<ChooseProfile>("Profile");
                                break;
                        }
                    // Publish only after every declared method has bound successfully.
                    if (simulation != null) Simulations.Add(ext.Mode!,simulation);
                    registrations.Add(ext);
                    if (h.Attach != null) Panels.Add(h.Attach);
                    Active.AttachBox ??= h.AttachBox;
                    Active.QueueBox ??= h.QueueBox;
                    Active.ReadBox ??= h.ReadBox;
                    Active.Append ??= h.Append;
                    Active.Owns ??= h.Owns;
                    Active.Modes ??= h.Modes;
                    Active.IsBadge ??= h.IsBadge;
                    Active.Hint ??= h.Hint;
                    Active.Profile ??= h.Profile;
                }
                catch (Exception e) { Trace.TraceWarning("Plugin {0}: {1}", dir, e.Message); }
            }
        }
        catch (Exception e) { Trace.TraceWarning("Plugin startup: {0}", e.Message); }
    }

    static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    public static void AttachBox(UserControl panel)
    {
        try { Active.AttachBox?.Invoke(panel); }
        catch (Exception e) { Trace.TraceWarning("Operator panel: {0}", e.Message); }
    }
    public static bool QueueBox(ToolboxViewModel tools, bool immediate)
    {
        if (!immediate && Active.QueueBox?.Invoke() is bool result) return result;
        return tools.StartOperBoxRecognitionTask(immediate);
    }
    public static void ReadBox(JObject? data, bool sync, int id)
    {
        if (sync && data != null && id > 0)
            try { Active.ReadBox?.Invoke(data,id); }
            catch (Exception e) { Trace.TraceWarning("Operator results: {0}", e.Message); }
    }
    public static void Attach(UserControl panel)
    {
        foreach (var attach in Panels)
            try { attach(panel); } catch (Exception e) { Trace.TraceWarning("Plugin panel: {0}", e.Message); }
    }
    public static (bool?, IEnumerable<int>) Append(AsstProxy proxy, AsstProxy.TaskType kind, AsstBaseTask task)
    {
        if (Active.Append != null) return Active.Append(proxy, kind, task);
        var (ok, id) = proxy.AsstAppendTaskWithEncoding(kind, task);
        return (ok, id > 0 ? [id] : []);
    }
    public static bool Owns(AsstSubTaskMsg? msg) => Active.Owns?.Invoke(msg) ?? false;
    public static Mode[] Modes(Mode[] entries)
    {
        var modes = Active.Modes?.Invoke(entries) ?? entries;
        return [..modes, ..Simulations.Values.Select(s=>s.Entry)];
    }

    // -1 falls through to MAA's existing launcher, 0/1 are the extension's start result.
    public static int StartSimulation(AsstProxy proxy, string mode, Season season)
    {
        if (previous==null && !Simulations.ContainsKey(mode)) return -1;
        try
        {
            if (proxy.AsstRunning()) return 0;
            previous?.Reset();
            previous=null;
            if (!Simulations.TryGetValue(mode,out var next)) return -1;
            previous=next;
            return next.Start(proxy,season) ? 1 : 0;
        }
        catch(Exception ex) { Trace.TraceWarning("Simulation start: {0}",ex); return 0; }
    }
    public static bool IsBadge(bool original, string mode) => original || (Active.IsBadge?.Invoke(mode) ?? false);
    public static string Hint(string original, string mode) =>
        Simulations.TryGetValue(mode,out var simulation) ? simulation.Hint(original,mode) :
            Active.Hint?.Invoke(original, mode) ?? original;
    public static string? Profile(ref string mode) => Active.Profile?.Invoke(ref mode);
}
