// Tailor - 0.2.95: compiles ahead, off the game's frame, the code its windows run. .NET compiles a method the first time it runs; the
// first draw, opening a piece and the first use of a brush or tab each paid for that on a frame (25 to 90 ms, frame-costs.log).
// Before, only the windows' own methods were done, not what they call: the piece's session, the gizmo and brush on your character,
// and .NET's own lists, sorts and searches over Tailor's own small types (each of those is compiled apart, for each type).
// This follows the calls, starting from the types given.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Tailor;

public sealed class WarmUp
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    /// <summary>A stop, should the calls ever lead somewhere endless (about 9,400 are followed now).</summary>
    const int Most = 30000;

    /// <summary>How far .NET's own code is followed: all of it would be 28,000 methods and 40 MB, and what's further in is small.</summary>
    const int Deep = 2;
    static readonly string[] Walks = { "MoveNext", "Dispose", "ToArray", "ToList", "GetEnumerator", "TryGetFirst", "GetCount", "ComputeKeys", "CompareAnyKeys", "CompareKeys" };

    static readonly OpCode[] One = new OpCode[256], Two = new OpCode[256];
    static WarmUp()
    {
        foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            if (f.GetValue(null) is OpCode o) { if (o.Size == 1) One[(byte)o.Value] = o; else Two[(byte)o.Value] = o; }
    }

    readonly Assembly _own;
    readonly HashSet<MethodBase> _seen = new();
    readonly HashSet<Type> _made = new(), _behind = new();
    readonly Queue<(MethodBase m, int deep)> _next = new();
    public int Compiled { get; private set; }

    WarmUp(Assembly own) => _own = own;

    /// <summary>Compiles every method of the types given and what they call in turn. Nothing is run but the types' own static
    /// tables (their lists of labels and search patterns, which would be made on their first use). It ends early once
    /// <paramref name="stop"/> says so.</summary>
    public static int Run(Func<bool> stop, params Type[] from)
    {
        var w = new WarmUp(typeof(WarmUp).Assembly);
        foreach (var t in from) w.Whole(t);
        while (w._next.Count > 0 && w._seen.Count < Most && !stop()) { var (m, deep) = w._next.Dequeue(); w.Do(m, deep); }
        foreach (var t in w._made)
            if (!stop() && t.Assembly == w._own && t.TypeInitializer != null) try { RuntimeHelpers.RunClassConstructor(t.TypeHandle); } catch { }
        return w.Compiled;
    }

    /// <summary>What a made thing does through its interfaces and base type.</summary>
    void Behind(Type t, int deep)
    {
        if (t.ContainsGenericParameters || !_behind.Add(t)) return;
        foreach (var m in t.GetMethods(All)) if (m.IsVirtual && (deep == 0 || Array.IndexOf(Walks, m.Name) >= 0)) Add(m, deep);
    }

    /// <summary>All of a type's methods, with the lambdas and local functions (in nested types the compiler makes).</summary>
    void Whole(Type t)
    {
        if (t.ContainsGenericParameters || !_made.Add(t)) return;
        foreach (var m in t.GetMethods(All)) Add(m);
        foreach (var c in t.GetConstructors(All)) if (!c.IsStatic) Add(c);
        foreach (var n in t.GetNestedTypes(All)) if (!t.IsGenericType) Whole(n);
    }

    void Add(MethodBase m, int deep = 0)
    {
        if (m.IsAbstract || m.ContainsGenericParameters || m.DeclaringType is { ContainsGenericParameters: true }) return;
        if (_seen.Add(m)) _next.Enqueue((m, deep));
    }

    void Do(MethodBase m, int deep)
    {
        try
        {
            var targs = m.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : Type.EmptyTypes;
            var margs = m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes;
            if (targs.Length + margs.Length == 0) RuntimeHelpers.PrepareMethod(m.MethodHandle);
            else
            {
                var h = new RuntimeTypeHandle[targs.Length + margs.Length];
                for (int i = 0; i < targs.Length; i++) h[i] = targs[i].TypeHandle;
                for (int i = 0; i < margs.Length; i++) h[targs.Length + i] = margs[i].TypeHandle;
                RuntimeHelpers.PrepareMethod(m.MethodHandle, h);
            }
            Compiled++;
            if (Follow(m) && deep < Deep) Calls(m, targs, margs, deep);
        }
        catch { }      // a method that can't be compiled ahead is compiled when it runs, as before
    }

    /// <summary>Tailor's own methods, and .NET's generic ones over somebody's own value types (those aren't compiled in advance).</summary>
    bool Follow(MethodBase m) => m.DeclaringType?.Assembly == _own || Apart(m);

    static bool Apart(MethodBase m)
    {
        if (m.IsGenericMethod) foreach (var a in m.GetGenericArguments()) if (Own(a)) return true;
        return m.DeclaringType is { IsGenericType: true } t && Array.Exists(t.GetGenericArguments(), Own);
    }

    static bool Own(Type t) => t.IsValueType && !t.IsPrimitive && !t.IsPointer
                               && (t.Assembly != typeof(object).Assembly || t.IsGenericType || t.Namespace == "System.Numerics");

    void Calls(MethodBase m, Type[] targs, Type[] margs, int deep)
    {
        var il = m.GetMethodBody()?.GetILAsByteArray();
        if (il == null) return;
        for (int i = 0; i < il.Length;)
        {
            var op = il[i] == 0xFE && i + 1 < il.Length ? Two[il[i + 1]] : One[il[i]];
            i += op.Size;
            if (op.OperandType is OperandType.InlineMethod or OperandType.InlineTok)
            {
                MemberInfo? to = null;
                try { to = m.Module.ResolveMember(BitConverter.ToInt32(il, i), targs, margs); } catch { }
                if (to is MethodBase called && called.DeclaringType is { } on)
                {
                    bool own = on.Assembly == _own;
                    if (own || Apart(called) || on.Assembly.GetName().Name?.StartsWith("Dalamud.Bindings", StringComparison.Ordinal) == true) Add(called, own ? 0 : deep + 1);
                    // a thing that's made is used through its interfaces too (a list's walker, a search's results)
                    if (op == OpCodes.Newobj && (own || Apart(called))) Behind(on, own ? 0 : deep + 1);
                }
            }
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
                _ => 4,
            };
        }
    }
}
