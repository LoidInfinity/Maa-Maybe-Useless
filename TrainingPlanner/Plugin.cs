using System.Windows.Controls;
using MaaWpfGui.Main;
using MaaWpfGui.Models;
using MaaWpfGui.Models.AsstTasks;
using TrainingPlanner;

namespace MaybeExtension;

public static class Plugin
{
    public static void Attach(UserControl control) => Planner.Attach(control);
    public static (bool?, IEnumerable<int>) Append(AsstProxy proxy, AsstProxy.TaskType type, AsstBaseTask task) =>
        Planner.Append(proxy, type, task);
    public static bool Owns(AsstSubTaskMsg? msg) => Planner.Owns(msg);
}
