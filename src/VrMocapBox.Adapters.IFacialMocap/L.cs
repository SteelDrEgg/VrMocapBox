using VrMocapBox.Core;

namespace VrMocapBox.Adapters.IFacialMocap;

/// <summary>Text lookup for this assembly: registers its embedded locale files on first use and forwards to <see cref="Loc"/>.</summary>
internal static class L
{
    static L() => Loc.RegisterAssembly(typeof(L).Assembly);

    public static string T(string key) => Loc.T(key);
    public static string F(string key, params object?[] args) => Loc.F(key, args);
    public static string N(string key, long count, params object?[] args) => Loc.N(key, count, args);
}
