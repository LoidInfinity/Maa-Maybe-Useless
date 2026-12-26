using MaaWpfGui.Utilities.ValueType;
namespace MaybeExtension;

public static class Plugin
{
    const string Key = "badge_independent";
    public static LocalizedEntry<string>[] Modes(LocalizedEntry<string>[] original) =>
        [.. original, (Key, "刷角标（独立模拟）")];
    public static bool IsBadge(string mode) => mode == Key;
    public static string Hint(string original, string mode) => mode == Key ?
        "独立模拟 · 刷角标　请使用默认主题，在卫戍协议主页启动，预先选好规程等级 1。局数只累计胜局，失败后会再次尝试，可手动停止。" : original;
    public static string Profile(ref string mode)
    {
        var independent = mode == Key;
        if (independent) mode = "badge";
        return "maamaybeuseless/stronghold/" + (independent ? "Independent" : "Original");
    }
}
