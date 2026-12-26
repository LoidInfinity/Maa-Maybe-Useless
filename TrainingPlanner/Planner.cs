using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using MaaWpfGui.Configuration.Factory;
using MaaWpfGui.Configuration.Single.MaaTask;
using MaaWpfGui.Constants.Enums;
using MaaWpfGui.Helper;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using MaaWpfGui.Models.AsstTasks;
using AsstTaskType = MaaWpfGui.Services.AsstTaskType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TrainingPlanner;

internal record Operator(string Id, string Name, string Role, string Role_cn, string[] Skills)
{
    public override string ToString() => $"{Name} · {Role_cn}";
}

internal record Entry(string OperatorId, int Skill, int Target)
{
    [JsonIgnore] internal Operator Op => Planner.Units[OperatorId];
    [JsonIgnore] internal string Label => $"{Op.Name} · {Op.Role_cn}  /  {Skill}技能 {Op.Skills[Skill - 1]}";
    public bool Done { get; set; }
    public string Status { get; set; } = "待训练";

    public OperProgressTask.Plan ToPlan()
    {
        var skill = OperProgressTask.SkillMastery.Of(
            Skill == 1 ? Target : 0, Skill == 2 ? Target : 0, Skill == 3 ? Target : 0);
        return new(Enum.Parse<OperatorRole>(Op.Role), Op.Name, 0, 0, skill, false);
    }
}

internal class QueueFile
{
    public bool Enabled { get; set; }
    public bool AutoSynthesis { get; set; }
    public List<Entry> Entries { get; set; } = [];
    public void Validate()
    {
        HashSet<(string, int)> seen = [];
        foreach (var e in Entries)
        {
            if (!Planner.Units.TryGetValue(e.OperatorId, out var op) ||
                e.Skill < 1 || e.Skill > op.Skills.Length || e.Skill > 3 ||
                e.Target is < 1 or > 3 || !seen.Add((e.OperatorId, e.Skill)))
                throw new InvalidDataException("清单有无效或重复的干员技能，请检查保存的配置。");
        }
    }

    public static QueueFile Read(string path)
    {
        if (!File.Exists(path)) return new();
        var q = JsonConvert.DeserializeObject<QueueFile>(File.ReadAllText(path))
            ?? throw new InvalidDataException("训练清单为空或损坏");
        q.Validate();
        return q;
    }

    static readonly object Sync = new();
    public static void Update(string path, Action<QueueFile> change)
    {
        lock (Sync)
        {
            var queue = Read(path);
            change(queue);
            queue.Save(path);
        }
    }

    public void Save(string path)
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(this, Formatting.Indented));
        File.Move(temp, path, true);
    }
}

// One snapshot per submitted native task. Completion callbacks may arrive while
// another profile is active or after the user edited a pending goal.
internal sealed class Batch(string path, List<Entry> rows, bool autoSynthesis = false)
{
    int index;
    public string? Accept(JObject details)
    {
        if (index >= rows.Count) return null;
        var submitted = rows[index];
        if ((string?)details["name"] != submitted.Op.Name ||
            !string.Equals((string?)details["role"],submitted.Op.Role,StringComparison.OrdinalIgnoreCase))
            return null;
        var a = details["skill_mastery"] as JArray;
        int level = a?.Count == 3 ? (int?)a[submitted.Skill - 1] ?? 0 : 0;
        var detail = (string?)details["result_detail"];
        if (detail is "AlreadySatisfied" or "Completed" or "PrerequisiteTraining" or "1" or "0" or "10" &&
            ((string?)details["result"] != "Success" || level is <1 or >3 || a!.Count(v=>(int)v! != 0)!=1))
            return null;
        var done = (detail is "AlreadySatisfied" or "1") && level >= submitted.Target;
        var status = detail switch {
            "AlreadySatisfied" or "1" when done => $"已完成 · 专{level}",
            "Completed" or "0" or "PrerequisiteTraining" or "10" => $"已开训 · 专{level}",
            "TrainingRoomBusy" or "9" => "训练室占用",
            "OperatorNotFound" or "3" => "未找到干员",
            "ResourceInsufficient" or "2" => autoSynthesis ? "未补齐材料" : "材料不足 · 自动合成已关闭",
            "FormulaLocked" or "6" => "配方未解锁",
            "PrerequisiteNotMet" or "4" => "需精二、技能7级",
            "Interrupt" or "11" => "已中断",
            _ => "待复核 · 识别失败",
        };
        ++index;
        QueueFile.Update(path, q => {
            var row = q.Entries.Find(e => e.OperatorId == submitted.OperatorId &&
                e.Skill == submitted.Skill && e.Target == submitted.Target);
            if (row == null) return;
            row.Done = done;
            row.Status = status;
        });
        return $"{submitted.Label}　{status}";
    }
}

public static class Planner
{
    const string SynthesisKey = "maybe_training_synthesis";
    sealed class MasteryTask(bool enabled) : AsstOperProgressTask
    {
        public override (AsstTaskType TaskType, JObject Params) Serialize()
        {
            var payload = base.Serialize();
            payload.Params[SynthesisKey] = enabled;
            return payload;
        }
    }

    sealed class ContinueTask(AsstInfrastTask source) : AsstBaseTask
    {
        public override AsstTaskType TaskType => source.TaskType;
        public override (AsstTaskType TaskType, JObject Params) Serialize()
        {
            var payload = source.Serialize();
            payload.Params[SynthesisKey] = true;
            return payload;
        }
    }

    static readonly ConcurrentDictionary<int,byte> Continuing = new();
    static readonly ConcurrentDictionary<int,MasteryReturn> Returns = new();
    internal static void AttachSynthesis(StackPanel root, Func<string> profile)
    {
        foreach (var group in root.Children.OfType<StackPanel>())
        {
            var anchor = group.Children.OfType<CheckBox>().FirstOrDefault(c =>
                c.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path?.Path == "ContinueTraining");
            if (anchor == null) continue;
            if (group.Children.OfType<CheckBox>().Any(c => c.Name == "MaybeTrainingSynthesis")) return;
            var toggle = new CheckBox {
                Name = "MaybeTrainingSynthesis", Margin = anchor.Margin,
                Content = new MaaWpfGui.Styles.Controls.TextBlock {
                    Text = "专精材料不足时自动合成", TextWrapping = TextWrapping.Wrap },
                ToolTip = "适用于当前技能续训和专精计划。缺料时会先合成所需原料，消耗材料、龙门币和干员心情。"
            };
            bool loading = false;
            void Reload()
            {
                loading = true;
                try { toggle.IsChecked = QueueFile.Read(PathFor(profile())).AutoSynthesis; }
                catch { toggle.IsChecked = false; }
                finally { loading = false; }
            }
            void Save(object sender, RoutedEventArgs args)
            {
                if (loading) return;
                try { QueueFile.Update(PathFor(profile()), q => q.AutoSynthesis = toggle.IsChecked == true); }
                catch (Exception ex)
                {
                    Reload();
                    MessageBox.Show(ex.Message, "自动合成设置保存失败");
                }
            }
            toggle.Loaded += (_,_) => Reload();
            toggle.DataContextChanged += (_,_) => Reload();
            toggle.IsVisibleChanged += (_,_) => { if (toggle.IsVisible) Reload(); };
            toggle.Checked += Save;
            toggle.Unchecked += Save;
            group.Children.Insert(group.Children.IndexOf(anchor) + 1, toggle);
            return;
        }
    }

    internal static string Dir => Path.Combine(AppContext.BaseDirectory, "Training");
    internal static string Resource(string name)
    {
        using var reader=new StreamReader(typeof(Planner).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("缺少训练室数据 "+name));
        return reader.ReadToEnd();
    }
    static readonly Lazy<Dictionary<string,Operator>> Catalog = new(() =>
        JsonConvert.DeserializeObject<List<Operator>>(Resource("operators.json"))!
            .ToDictionary(o => o.Id));
    internal static Dictionary<string,Operator> Units => Catalog.Value;
    internal static string PathFor(string profile) => Path.Combine(Dir, "plans",
        Convert.ToHexString(Encoding.UTF8.GetBytes(profile)) + ".json");
    static readonly ConcurrentDictionary<int,Batch> Active = new();
    static void Log(string text) => Instances.TaskQueueViewModel.AddLog("训练室　" + text);

    public static void Attach(UserControl control)
    {
        if (control.Content is not StackPanel panel) return;
        AttachSynthesis(panel, () => ConfigFactory.Root.Current);
        if (panel.Children.OfType<Button>().Any(b => b.Name == "MaybeTrainingPlan")) return;
        var button = new Button { Name = "MaybeTrainingPlan", Margin = new Thickness(0, 5, 0, 6), MinHeight = 32,
            Content = "训练室 · 专精计划", HorizontalAlignment = HorizontalAlignment.Stretch };
        void Refresh()
        {
            try
            {
                var q = QueueFile.Read(PathFor(ConfigFactory.Root.Current));
                int remaining = q.Entries.Count(e => !e.Done);
                button.Content = "训练室 · 专精计划" + (!q.Enabled ? "" :
                    remaining == 0 ? "  已完成" : $"  ({remaining})");
            }
            catch { button.Content = "训练室 · 检查清单"; }
        }
        if (control.TryFindResource("ButtonDefault") is Style style) button.Style=style;
        button.ToolTip="安排干员技能专精，查看预计消耗";
        button.Loaded += (_,_) => Refresh();
        button.IsVisibleChanged += (_,_) => { if (button.IsVisible) Refresh(); };
        button.Click += (_,_) => {
            try
            {
                var dialog = new Editor(ConfigFactory.Root.Current) { Owner = Window.GetWindow(control) };
                dialog.ShowDialog();
                Refresh();
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "训练室清单打开失败"); }
        };
        panel.Children.Insert(0, button);
    }

    // Called in the native Infrast serializer after the weekly schedule check.
    public static (bool?, IEnumerable<int>) Append(AsstProxy proxy, AsstProxy.TaskType type, AsstBaseTask task)
    {
        string path = PathFor(ConfigFactory.Root.Current);
        var currentIds=Instances.TaskQueueViewModel.TaskItemViewModels.SelectMany(row=>row.TaskIds);
        var result = Submit(path,(AsstInfrastTask)task,proxy.AsstAppendTaskWithEncoding,Log,currentIds,
            () => MasteryReturn.Enable(proxy));
        proxy.AsstSubTaskMsgEvent -= Receive;
        proxy.AsstSubTaskMsgEvent += Receive;
        return result;
    }

    internal static (bool?, IEnumerable<int>) Submit(string path,AsstInfrastTask task,
        Func<AsstProxy.TaskType,AsstBaseTask,(bool,int)> append,Action<string> log,
        IEnumerable<int>? currentIds=null,Func<bool>? loadRecovery=null)
    {
        // The queue clears all IDs before every run, including interrupted runs.
        // Copied infrastructure tasks must not submit the same plan twice.
        var queued=currentIds?.ToHashSet() ?? [];
        foreach (var prior in Active.Keys)
            if (!queued.Contains(prior)) Active.TryRemove(prior,out _);
        foreach (var prior in Continuing.Keys)
            if (!queued.Contains(prior)) Continuing.TryRemove(prior,out _);
        foreach(var prior in Returns.Keys)
            if(!queued.Contains(prior)) Returns.TryRemove(prior,out _);
        QueueFile q;
        try { q = QueueFile.Read(path); }
        catch (Exception ex)
        {
            log("清单异常，本次停用续训和专精计划。" + ex.Message);
            task.ContinueTraining = false;
            q = new();
        }
        if (q.Enabled) task.ContinueTraining = false;
        if (q.AutoSynthesis && task.Facilitys.Contains("Training") &&
            (task.ContinueTraining || (q.Enabled && q.Entries.Any(e => !e.Done))) &&
            loadRecovery!=null && !loadRecovery())
        {
            log("返回训练室的任务资源加载失败，本次已关闭自动合成。");
            q.AutoSynthesis=false;
        }
        var autoContinue = task.ContinueTraining && q.AutoSynthesis && task.Facilitys.Contains("Training");
        var (ok, id) = append(AsstProxy.TaskType.Infrast, autoContinue ? new ContinueTask(task) : task);
        if (!ok) return (false, []);
        if (autoContinue) { Continuing[id] = 0; Returns[id]=new(); }
        var pending = q.Entries.Where(e => !e.Done).ToList();
        if (!q.Enabled || pending.Count == 0 || !Active.IsEmpty) return (true, [id]);
        if (!task.Facilitys.Contains("Training"))
        {
            log("换班设施未勾选训练室，本次跳过专精计划。");
            return (true, [id]);
        }
        var mastery = new MasteryTask(q.AutoSynthesis) { Plans = pending.Select(e => e.ToPlan()).ToList() };
        var (accepted, tid) = append(AsstProxy.TaskType.OperProgress, mastery);
        if (!accepted)
        {
            log("核心拒绝了专精计划，请核对干员及资源版本。基建任务仍会运行。");
            return (true, [id]);
        }
        Active[tid] = new(path, pending, q.AutoSynthesis);
        if(q.AutoSynthesis) Returns[tid]=new();
        log($"基建后按顺序检查 {pending.Count} 个目标，{(q.AutoSynthesis ? "缺料时尝试自动合成" : "材料不足时跳过")}。");
        return (true, [id,tid]);
    }

    public static bool Owns(AsstSubTaskMsg? msg) => msg != null && Active.ContainsKey(msg.TaskId);
    static void Receive(AsstMsg type, AsstSubTaskMsg? msg)
    {
        if (msg == null || (!Active.TryGetValue(msg.TaskId, out var batch) &&
                            !Continuing.ContainsKey(msg.TaskId))) return;
        try
        {
            if (Returns.TryGetValue(msg.TaskId,out var recovery))
                recovery.Receive(Instances.AsstProxy,type,msg,Log);
            if (msg.What == "OperProgressSummary")
            {
                Active.TryRemove(msg.TaskId, out _);
                Returns.TryRemove(msg.TaskId, out _);
            }
            else if (msg.What == "MaterialSynthesisCraft" && msg.Details is { } craft)
                Log($"准备合成 {craft["material"]} × {craft["count"]}");
            else if (msg.What == "MaterialSynthesisCompleted") Log("已补齐当前材料，返回训练室复核。");
            else if (msg.What == "MaterialSynthesisFailed")
                Log((string?)msg.Details?["result"] switch {
                    "insufficient_resources" => "加工原料不足",
                    "operator_unavailable" => "无可用加工干员，请检查心情",
                    "unsupported" => "配方不可用或达到合成上限",
                    "navigation_failed" => "加工站页面识别失败",
                    _ => "合成未完成，请复核库存",
                });
            else if (msg.What == "OperProgressDetail" && msg.Details != null &&
                     batch?.Accept(msg.Details) is string line) Log(line);
        }
        catch (Exception ex) { Log("无法保存训练记录。" + ex.Message); }
    }
}
