using MaaWpfGui.Utilities.ValueType;
namespace MaybeExtension;

public static class Plugin
{
    const string Key = "badge_independent";
    public static LocalizedEntry<string>[] Modes(LocalizedEntry<string>[] original) =>
        [
            .. original.Select(entry => entry.Value == "badge"
                ? entry with { LocalizationKey = "刷角标（极速模拟）" }
                : entry),
            (Key, "刷角标（独立模拟）")
        ];
    public static bool IsBadge(string mode) => mode == Key;
    public static string Hint(string original, string mode) => mode == Key ?
        "极速模拟回合数更少，明显快于独立模拟。建议先刷完极速模拟支持的策略，再用独立模拟补齐剩余角标。\n" +
        "请使用默认主题，预先选好规程等级 1，在卫戍协议主页启动。局数只累计胜局，失败后会再次尝试，可手动停止。" : original;
    public static string Profile(ref string mode)
    {
        var independent = mode == Key;
        if (independent) mode = "badge";
        return "maamaybeuseless/stronghold/" + (independent ? "Independent" : "Original");
    }
}
