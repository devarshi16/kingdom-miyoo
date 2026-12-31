using System;
using System.Reflection;
using UnityEngine;

class CloneRendererRegression
{
    static int Main()
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var names = new[] { "m_InDynamicList", "m_InStaticChunk" };
        var source = new GameObject("tile").AddComponent<SpriteRenderer>();
        foreach (var n in names) typeof(SpriteRenderer).GetField(n, flags).SetValue(source, true);
        var copy = ((GameObject)UnityEngine.Object.Instantiate((UnityEngine.Object)source.gameObject)).GetComponent<SpriteRenderer>();
        foreach (var n in names)
            if ((bool)typeof(SpriteRenderer).GetField(n, flags).GetValue(copy)) { Console.WriteLine("FAIL: clone kept " + n); return 1; }
        Console.WriteLine("OK: a cloned sprite starts outside the draw lists");
        return 0;
    }
}
