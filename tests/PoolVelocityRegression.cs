using System;
using KNL;
using UnityEngine;

class PoolVelocityRegression
{
    static int Main()
    {
        World.ActiveScene = new SceneTag("pool velocity");
        var item = new GameObject("bow");
        var body = item.AddComponent<Rigidbody2D>();
        body.velocity = new Vector2(2, 3); body.angularVelocity = 90f;
        Physics2DSystem.Step();
        item.SetActive(false); item.SetActive(true);              // back from the pool
        item.transform.position = Vector3.zero; body.isKinematic = true; // placed on the shop post
        for (int i = 0; i < 150; i++) Physics2DSystem.Step();
        var p = item.transform.position;
        if (p.x != 0f || p.y != 0f || body.angularVelocity != 0f) { Console.WriteLine("FAIL: pooled item moved to " + p.x + "," + p.y); return 1; }
        Console.WriteLine("OK: a reused item stays where it is placed");
        return 0;
    }
}
