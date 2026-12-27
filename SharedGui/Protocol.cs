namespace Maybe;

// The same ABI validation runs in the installer and in the embedded host.
// Strings keep receipt equality value-based for the transaction guard.
internal sealed record Extension(int Api, string Hooks, string Assembly, string? Mode = null)
{
    public const int Current = 1;
    public const string Panel = "infrast.panel";
    public const string Submit = "infrast.submit";
    public const string Progress = "operprogress.filter";
    public const string OperBox = "operbox.deep";
    public const string Modes = "stronghold.mode";
    internal string[] Slots => Hooks.Split(',');
    public bool Valid()
    {
        if (Api != Current || string.IsNullOrEmpty(Hooks) || string.IsNullOrEmpty(Assembly)
            || Assembly.Length > 64 || !Assembly.StartsWith("Maybe.", StringComparison.Ordinal)
            || Assembly.Length == 6 || !Assembly.All(c => char.IsAsciiLetterOrDigit(c) || c == '.')) return false;
        if (Mode != null && (Hooks != Modes || Mode.Length is 0 or > 48 ||
            !Mode.StartsWith("mmu_", StringComparison.Ordinal) ||
            !Mode.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))) return false;
        var keys = Slots;
        return keys.Length == keys.Distinct().Count() &&
            keys.All(k => k is Panel or Submit or Progress or Modes or OperBox);
    }
    public string? Conflict(Extension peer)
    {
        if (string.Equals(Assembly, peer.Assembly, StringComparison.OrdinalIgnoreCase)) return Assembly;
        return Slots.Intersect(peer.Slots).FirstOrDefault(k => k != Panel && !(k == Modes && Mode != peer.Mode));
    }
    public static string Module(string host) => $"modules/{host}/Plugin.dll";
}

internal sealed record Receipt(string Plugin, string Version, string HostVersion, DateTimeOffset InstalledAt,
    Extension? Extension = null, string? ModuleHash = null, RuntimeNeed? Runtime = null);

// API 1 separates the module contract from the identity of the binary provider.
internal sealed record RuntimeNeed(string Minimum, string Features)
{
    internal static bool ValidList(string names)
    {
        if (string.IsNullOrEmpty(names) || names.Length > 512) return false;
        var items = names.Split(',');
        return items.Distinct().Count() == items.Length &&
            items.All(x => x.Length is > 0 and <= 64 &&
                x.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_'));
    }
}

internal sealed record RuntimeStamp(string Version, int Api, string Features, string HostVersion,
                                    string Exe, string Gui, string Core)
{
    public const string Folder = ".runtime";
    internal bool Supports(Extension ext, RuntimeNeed? need) =>
        Api == Extension.Current && ext.Api == Api && need != null &&
        System.Version.TryParse(Version, out var actual) &&
        System.Version.TryParse(need.Minimum, out var minimum) && actual >= minimum &&
        RuntimeNeed.ValidList(Features) && RuntimeNeed.ValidList(need.Features) &&
        !need.Features.Split(',').Except(Features.Split(',')).Any();
}
