// KNL 2D physics: a small clean-room subset sized for Kingdom (not Box2D).
//  - bodies: dynamic (gravity, drag, constraints, collision response against static/kinematic
//    colliders), kinematic (move by velocity), static
//  - colliders: box, circle, polygon (AABB for contacts, exact point-in-polygon for point
//    queries), edge chains (ground)
//  - triggers + collisions: Enter/Stay/Exit messages with Unity's rules (needs a Rigidbody2D on
//    one side, layer collision matrix, messages also reach disabled behaviours)
//  - queries: OverlapPoint/Area/Circle (+All/NonAlloc), Raycast, LinecastNonAlloc, Collider2D.Cast
//  - broadphase: sweep-and-prune on x (Kingdom's world is essentially one-dimensional)
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace UnityEngine
{
    public partial class Rigidbody2D
    {
        internal static readonly List<Rigidbody2D> s_All = new List<Rigidbody2D>();
        internal int m_BodyType;   // 0 dynamic, 1 kinematic, 2 static
        internal Vector2 m_Velocity; internal float m_AngularVelocity;
        internal float m_Mass = 1f, m_Drag, m_AngularDrag = 0.05f, m_GravityScale = 1f;
        internal bool m_Simulated = true; internal RigidbodyConstraints2D m_Constraints;
        internal Vector2 m_CenterOfMass;
        public Vector2 velocity { get { return m_Velocity; } set { m_Velocity = value; } }
        public float angularVelocity { get { return m_AngularVelocity; } set { m_AngularVelocity = value; } }
        public bool isKinematic { get { return m_BodyType == 1; } set { m_BodyType = value ? 1 : 0; } }
        public bool simulated { get { return m_Simulated; } set { if (m_Simulated == value) return; m_Simulated = value; KNL.Physics2DSystem.MarkStructureDirty(); } }
        public float mass { get { return m_Mass; } set { m_Mass = Mathf.Max(1e-4f, value); } }
        public float drag { get { return m_Drag; } set { m_Drag = value; } }
        public float angularDrag { get { return m_AngularDrag; } set { m_AngularDrag = value; } }
        public float gravityScale { get { return m_GravityScale; } set { m_GravityScale = value; } }
        public RigidbodyConstraints2D constraints { get { return m_Constraints; } set { m_Constraints = value; } }
        public Vector2 position { get { return transform.position; } set { var p = transform.position; transform.position = new Vector3(value.x, value.y, p.z); } }
        public float rotation {
            get { return transform.eulerAngles.z; }
            set {
                var t = transform; var q = t.rotation;
                if (q.x == 0f && q.y == 0f) t.rotation = Quaternion.Euler(0f,0f,value);
                else { var e = t.eulerAngles; t.eulerAngles = new Vector3(e.x,e.y,value); }
            }
        }
        public Vector2 centerOfMass { get { return m_CenterOfMass; } set { m_CenterOfMass = value; } }
        public Vector2 worldCenterOfMass { get { return transform.TransformPoint(m_CenterOfMass); } }
        public void MovePosition(Vector2 p) { position = p; }
        public void MoveRotation(float a) { rotation = a; }
        public void WakeUp() { }
        public void Sleep() { }
        public bool IsSleeping() { return false; }
        public void AddForce(Vector2 f) { AddForce(f, ForceMode2D.Force); }
        public void AddForce(Vector2 f, ForceMode2D mode)
        {
            if (m_BodyType != 0) return;
            m_Velocity += mode == ForceMode2D.Impulse ? f / m_Mass : f / m_Mass * Time.fixedDeltaTime;
        }
        public void AddForceAtPosition(Vector2 f, Vector2 p) { AddForceAtPosition(f, p, ForceMode2D.Force); }
        public void AddForceAtPosition(Vector2 f, Vector2 p, ForceMode2D mode)
        {
            AddForce(f, mode);
            var r = p - worldCenterOfMass;
            AddTorque(r.x * f.y - r.y * f.x, mode);
        }
        public void AddTorque(float t) { AddTorque(t, ForceMode2D.Force); }
        public void AddTorque(float t, ForceMode2D mode)
        {
            if (m_BodyType != 0) return;
            float inertia = m_Mass * 0.25f;
            m_AngularVelocity += (mode == ForceMode2D.Impulse ? t / inertia : t / inertia * Time.fixedDeltaTime) * Mathf.Rad2Deg;
        }
    }

    public partial class Collider2D
    {
        internal static readonly List<Collider2D> s_All = new List<Collider2D>();
        internal bool m_IsTrigger; internal Vector2 m_Offset; internal PhysicsMaterial2D m_Material;
        internal Rigidbody2D m_CachedRb;
        internal bool m_RbCached;
        internal int m_RbVersion = -1;
        internal KNL.Aabb m_CachedAabb;
        internal int m_AabbStamp = -1;
        public bool isTrigger { get { return m_IsTrigger; } set { m_IsTrigger = value; } }
        public Vector2 offset { get { return m_Offset; } set { m_Offset = value; m_AabbStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); } }
        public PhysicsMaterial2D sharedMaterial { get { return m_Material; } set { m_Material = value; } }
        public Rigidbody2D attachedRigidbody
        {
            get
            {
                int version = gameObject != null ? gameObject.m_Transform.m_BodyTopologyStamp : -1;
                if (m_RbCached && m_RbVersion == version && (m_CachedRb == null || !m_CachedRb.m_Destroyed)) return m_CachedRb;
                m_CachedRb = gameObject != null ? FindAttachedBody(gameObject) : null;
                m_RbCached = true;
                m_RbVersion = version;
                return m_CachedRb;
            }
        }
        static Rigidbody2D FindAttachedBody(GameObject go)
        {
            // This hot closed-type lookup has the same active-ancestor and first-component
            // rules as GetComponentInParent(Type), without reflection on every component.
            for (var t = go.m_Transform; t != null; t = t.m_Parent)
            {
                var g = t.m_GameObject;
                if (!g.activeInHierarchy) continue;
                var components = g.m_Components;
                for (int i = 0; i < components.Count; i++)
                {
                    var rb = components[i] as Rigidbody2D;
                    if (ReferenceEquals(rb, null)) continue;
                    if (rb != null) return rb;
                    break; // The Type API also skips this ancestor if its first body is destroyed.
                }
            }
            return null;
        }
        public Bounds bounds { get { var a = KNL.Physics2DSystem.AabbOf(this); return new Bounds(new Vector3((a.x0 + a.x1) / 2, (a.y0 + a.y1) / 2, transform.position.z), new Vector3(a.x1 - a.x0, a.y1 - a.y0, 0)); } }
        public bool OverlapPoint(Vector2 p) { return KNL.Physics2DSystem.ContainsPoint(this, p); }
        public bool IsTouching(Collider2D other) { return KNL.Physics2DSystem.Overlaps(this, other); }
        public int Cast(Vector2 dir, RaycastHit2D[] results) { return Cast(dir, results, float.PositiveInfinity); }
        public int Cast(Vector2 dir, RaycastHit2D[] results, float distance) { return KNL.Physics2DSystem.Cast(this, dir, results, distance); }
        internal virtual void LocalPoints(List<Vector2> pts) { }
    }

    public sealed partial class BoxCollider2D
    {
        internal Vector2 m_Size = Vector2.one;
        public Vector2 size { get { return m_Size; } set { m_Size = value; m_AabbStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); } }
        internal override void LocalPoints(List<Vector2> p)
        {
            var h = m_Size * 0.5f;
            p.Add(m_Offset + new Vector2(-h.x, -h.y)); p.Add(m_Offset + new Vector2(h.x, -h.y));
            p.Add(m_Offset + new Vector2(h.x, h.y)); p.Add(m_Offset + new Vector2(-h.x, h.y));
        }
    }
    public sealed partial class CircleCollider2D
    {
        internal float m_Radius = 0.5f;
        public float radius { get { return m_Radius; } set { m_Radius = value; m_AabbStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); } }
        internal override void LocalPoints(List<Vector2> p)
        {
            p.Add(m_Offset + new Vector2(-m_Radius, -m_Radius)); p.Add(m_Offset + new Vector2(m_Radius, -m_Radius));
            p.Add(m_Offset + new Vector2(m_Radius, m_Radius)); p.Add(m_Offset + new Vector2(-m_Radius, m_Radius));
        }
    }
    public sealed partial class PolygonCollider2D
    {
        internal List<Vector2[]> m_Paths = new List<Vector2[]>();
        internal Vector2[][] m_WorldPaths;
        internal float[] m_WorldPathSigns;
        internal int m_WorldPathsStamp = -1;
        public int pathCount { get { return m_Paths.Count; } set { while (m_Paths.Count < value) m_Paths.Add(new Vector2[0]); while (m_Paths.Count > value) m_Paths.RemoveAt(m_Paths.Count - 1); m_AabbStamp = -1; m_WorldPathsStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); } }
        public Vector2[] GetPath(int i) { return i < m_Paths.Count ? (Vector2[])m_Paths[i].Clone() : new Vector2[0]; }
        public void SetPath(int i, Vector2[] pts) { pathCount = Mathf.Max(pathCount, i + 1); m_Paths[i] = (Vector2[])pts.Clone(); m_AabbStamp = -1; m_WorldPathsStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); }
        public Vector2[] points { get { return GetPath(0); } set { SetPath(0, value); } }
        internal override void LocalPoints(List<Vector2> p) { foreach (var path in m_Paths) foreach (var v in path) p.Add(v + m_Offset); }
    }
    public sealed partial class EdgeCollider2D
    {
        internal Vector2[] m_Points = { new Vector2(-0.5f, 0), new Vector2(0.5f, 0) };
        public Vector2[] points { get { return (Vector2[])m_Points.Clone(); } set { m_Points = value ?? new Vector2[0]; m_AabbStamp = -1; m_WorldPointsStamp = -1; KNL.Physics2DSystem.MarkStaticColliderMoved(); } }
        public int pointCount { get { return m_Points.Length; } }
        internal override void LocalPoints(List<Vector2> p) { foreach (var v in m_Points) p.Add(v + m_Offset); }
        internal Vector2[] m_WorldPoints;
        internal int m_WorldPointsStamp = -1;
    }

    public sealed partial class PhysicsMaterial2D
    {
        internal float m_Friction = 0.4f, m_Bounciness;
        public float friction { get { return m_Friction; } set { m_Friction = value; } }
        public float bounciness { get { return m_Bounciness; } set { m_Bounciness = value; } }
    }

    public partial class Joint2D { }
    public partial class AnchoredJoint2D { }
    public sealed partial class TargetJoint2D
    {
        internal Vector2 m_Anchor, m_Target; internal float m_MaxForce = 1000f, m_Frequency = 5f, m_Damping = 1f;
        public Vector2 anchor { get { return m_Anchor; } set { m_Anchor = value; } }
        public Vector2 target { get { return m_Target; } set { m_Target = value; } }
        public float maxForce { get { return m_MaxForce; } set { m_MaxForce = value; } }
        public float frequency { get { return m_Frequency; } set { m_Frequency = value; } }
        public float dampingRatio { get { return m_Damping; } set { m_Damping = value; } }
    }

    public partial struct ContactPoint2D
    {
        internal Vector2 m_Point, m_Normal; internal Collider2D m_Collider, m_OtherCollider;
        public Vector2 point { get { return m_Point; } }
        public Vector2 normal { get { return m_Normal; } }
        public Collider2D collider { get { return m_Collider; } }
        public Collider2D otherCollider { get { return m_OtherCollider; } }
    }

    public partial class Collision2D
    {
        internal Collider2D m_Collider, m_OtherCollider; internal Rigidbody2D m_Rigidbody; internal Vector2 m_RelVel;
        internal ContactPoint2D[] m_Contacts = new ContactPoint2D[0];
        public Collider2D collider { get { return m_Collider; } }
        public Collider2D otherCollider { get { return m_OtherCollider; } }
        public Rigidbody2D rigidbody { get { return m_Rigidbody; } }
        public GameObject gameObject { get { return m_Rigidbody != null ? m_Rigidbody.gameObject : m_Collider != null ? m_Collider.gameObject : null; } }
        public Transform transform { get { return m_Rigidbody != null ? m_Rigidbody.transform : m_Collider != null ? m_Collider.transform : null; } }
        public ContactPoint2D[] contacts { get { return m_Contacts; } }
        public Vector2 relativeVelocity { get { return m_RelVel; } }
    }

    public partial struct RaycastHit2D
    {
        internal Collider2D m_Collider; internal Vector2 m_Point, m_Normal; internal float m_Distance, m_Fraction;
        public Collider2D collider { get { return m_Collider; } }
        public Rigidbody2D rigidbody { get { return m_Collider != null ? m_Collider.attachedRigidbody : null; } }
        public Transform transform { get { return m_Collider != null ? m_Collider.transform : null; } }
        public Vector2 point { get { return m_Point; } }
        public Vector2 normal { get { return m_Normal; } }
        public float distance { get { return m_Distance; } }
        public float fraction { get { return m_Fraction; } }
        public static implicit operator bool(RaycastHit2D h) { return h.m_Collider != null; }
    }

    public partial class Physics2D
    {
        public static Vector2 gravity { get { return KNL.Physics2DSystem.Gravity; } set { KNL.Physics2DSystem.Gravity = value; } }
        public static bool queriesHitTriggers { get; set; }
        public const int DefaultRaycastLayers = -5, AllLayers = -1, IgnoreRaycastLayer = 4;
        public static Collider2D OverlapPoint(Vector2 p) { return OverlapPoint(p, DefaultRaycastLayers); }
        public static Collider2D OverlapPoint(Vector2 p, int mask) { var l = KNL.Physics2DSystem.QueryPoint(p, mask); return l.Count > 0 ? l[0] : null; }
        public static int OverlapPointNonAlloc(Vector2 p, Collider2D[] r) { return OverlapPointNonAlloc(p, r, DefaultRaycastLayers); }
        public static int OverlapPointNonAlloc(Vector2 p, Collider2D[] r, int mask) { return KNL.Physics2DSystem.QueryPointNonAlloc(p, mask, r); }
        public static Collider2D OverlapArea(Vector2 a, Vector2 b) { return OverlapArea(a, b, DefaultRaycastLayers); }
        public static Collider2D OverlapArea(Vector2 a, Vector2 b, int mask) { var l = KNL.Physics2DSystem.QueryArea(a, b, mask); return l.Count > 0 ? l[0] : null; }
        public static Collider2D[] OverlapAreaAll(Vector2 a, Vector2 b) { return OverlapAreaAll(a, b, DefaultRaycastLayers); }
        public static Collider2D[] OverlapAreaAll(Vector2 a, Vector2 b, int mask) { return KNL.Physics2DSystem.QueryArea(a, b, mask).ToArray(); }
        public static int OverlapAreaNonAlloc(Vector2 a, Vector2 b, Collider2D[] r) { return OverlapAreaNonAlloc(a, b, r, DefaultRaycastLayers); }
        public static int OverlapAreaNonAlloc(Vector2 a, Vector2 b, Collider2D[] r, int mask) { return KNL.Physics2DSystem.QueryAreaNonAlloc(a, b, mask, r); }
        public static Collider2D OverlapCircle(Vector2 c, float rad) { return OverlapCircle(c, rad, DefaultRaycastLayers); }
        public static Collider2D OverlapCircle(Vector2 c, float rad, int mask) { var l = KNL.Physics2DSystem.QueryCircle(c, rad, mask); return l.Count > 0 ? l[0] : null; }
        public static Collider2D[] OverlapCircleAll(Vector2 c, float rad, int mask) { return KNL.Physics2DSystem.QueryCircle(c, rad, mask).ToArray(); }
        public static RaycastHit2D Raycast(Vector2 o, Vector2 d) { return Raycast(o, d, float.PositiveInfinity, DefaultRaycastLayers, float.NegativeInfinity, float.PositiveInfinity); }
        public static RaycastHit2D Raycast(Vector2 o, Vector2 d, float dist) { return Raycast(o, d, dist, DefaultRaycastLayers, float.NegativeInfinity, float.PositiveInfinity); }
        public static RaycastHit2D Raycast(Vector2 o, Vector2 d, float dist, int mask) { return Raycast(o, d, dist, mask, float.NegativeInfinity, float.PositiveInfinity); }
        public static RaycastHit2D Raycast(Vector2 o, Vector2 d, float dist, int mask, float minDepth, float maxDepth)
        { var l = KNL.Physics2DSystem.RayAll(o, d, dist, mask, minDepth, maxDepth); return l.Count > 0 ? l[0] : default(RaycastHit2D); }
        public static int LinecastNonAlloc(Vector2 a, Vector2 b, RaycastHit2D[] r) { return LinecastNonAlloc(a, b, r, DefaultRaycastLayers); }
        public static int LinecastNonAlloc(Vector2 a, Vector2 b, RaycastHit2D[] r, int mask)
        {
            var d = b - a; var l = KNL.Physics2DSystem.RayAll(a, d.normalized, d.magnitude, mask, float.NegativeInfinity, float.PositiveInfinity);
            int n = Mathf.Min(l.Count, r.Length); for (int i = 0; i < n; i++) r[i] = l[i]; return n;
        }
        public static bool GetIgnoreLayerCollision(int a, int b) { return !KNL.Physics2DSystem.LayersCollide(a, b); }
        static int Fill(List<Collider2D> l, Collider2D[] r) { int n = Mathf.Min(l.Count, r.Length); for (int i = 0; i < n; i++) r[i] = l[i]; return n; }
    }

    public partial class MaterialPropertyBlock
    {
        public void SetColor(int id, Color c) { SetColor(Shader.NameOf(id), c); }
        public void SetFloat(int id, float f) { SetFloat(Shader.NameOf(id), f); }
    }
}

namespace KNL
{
    public struct Aabb { public float x0, y0, x1, y1; public bool Overlaps(Aabb o) { return x0 <= o.x1 && x1 >= o.x0 && y0 <= o.y1 && y1 >= o.y0; } }

    public static class Physics2DSystem
    {
        public static Vector2 Gravity = new Vector2(0, -9.81f);
        static readonly uint[] layerMatrix = Enumerable.Repeat(0xFFFFFFFFu, 32).ToArray();
        public static int Steps;
        internal static float MaxTranslationSpeed=100f, MaxRotationSpeed=360f;

        public static void LoadSettings()
        {
            foreach (var e in World.File("globalgamemanagers").objects.Values)
            {
                if ((string)e["type"] != "Physics2DSettings" || !e.ContainsKey("data")) continue;
                var d = (JObj)e["data"];
                Gravity = Json.V2(d["m_Gravity"]);
                MaxTranslationSpeed=Json.F(d,"m_MaxTranslationSpeed",100f);MaxRotationSpeed=Json.F(d,"m_MaxRotationSpeed",360f);
                var m = (List<object>)d["m_LayerCollisionMatrix"];
                for (int i = 0; i < 32 && i < m.Count; i++) layerMatrix[i] = (uint)(double)m[i];
            }
        }
        public static bool LayersCollide(int a, int b) { return (layerMatrix[a & 31] & (1u << (b & 31))) != 0; }
        internal static uint CollisionMask(int layer) { return layerMatrix[layer & 31]; }

        // ---------------------------------------------------------------- shapes
        static readonly List<Vector2> tmp = new List<Vector2>();
        public static Aabb AabbOf(Collider2D c)
        {
            var t = c.transform;
            if (t != null)
            {
                t.UpdateWorld();
                if (c.m_AabbStamp == t.m_Stamp && c.m_AabbStamp != -1) return c.m_CachedAabb;
            }
            Aabb a;
            var box = c as BoxCollider2D;
            if (box != null)
            {
                if (t != null && t.m_LocalRotation.z == 0f && t.m_LocalRotation.w == 1f && (t.m_Parent == null || t.m_Parent.m_LocalRotation.z == 0f))
                {
                    var pos = t.position;
                    var scale = t.lossyScale;
                    float cx = pos.x + box.m_Offset.x * scale.x;
                    float cy = pos.y + box.m_Offset.y * scale.y;
                    float hx = Mathf.Abs(box.m_Size.x * 0.5f * scale.x);
                    float hy = Mathf.Abs(box.m_Size.y * 0.5f * scale.y);
                    a = new Aabb { x0 = cx - hx, x1 = cx + hx, y0 = cy - hy, y1 = cy + hy };
                    c.m_CachedAabb = a;
                    if (t != null) c.m_AabbStamp = t.m_Stamp;
                    return a;
                }
            }
            tmp.Clear(); c.LocalPoints(tmp);
            var m = t != null ? t.localToWorldMatrix : Matrix4x4.identity;
            a = new Aabb { x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue };
            if (tmp.Count == 0) { var p = m.MultiplyPoint3x4(Vector3.zero); a.x0 = a.x1 = p.x; a.y0 = a.y1 = p.y; }
            else
            {
                int count = tmp.Count;
                for (int i = 0; i < count; i++)
                {
                    var p = m.MultiplyPoint3x4(tmp[i]);
                    if (p.x < a.x0) a.x0 = p.x; if (p.x > a.x1) a.x1 = p.x;
                    if (p.y < a.y0) a.y0 = p.y; if (p.y > a.y1) a.y1 = p.y;
                }
            }
            c.m_CachedAabb = a;
            if (t != null) c.m_AabbStamp = t.m_Stamp;
            return a;
        }

        public static bool ContainsPoint(Collider2D c, Vector2 p)
        {
            var a = AabbOf(c);
            if (p.x < a.x0 || p.x > a.x1 || p.y < a.y0 || p.y > a.y1) return false;
            var poly = c as PolygonCollider2D;
            if (poly != null)
            {
                var lp = (Vector2)c.transform.InverseTransformPoint(p) - poly.m_Offset;
                foreach (var path in poly.m_Paths) if (PointInPoly(path, lp)) return true;
                return false;
            }
            var circ = c as CircleCollider2D;
            if (circ != null)
            {
                var ctr = (Vector2)c.transform.TransformPoint(circ.m_Offset);
                float r = circ.m_Radius * Mathf.Max(Mathf.Abs(c.transform.lossyScale.x), Mathf.Abs(c.transform.lossyScale.y));
                return (p - ctr).sqrMagnitude <= r * r;
            }
            return !(c is EdgeCollider2D);
        }
        static bool PointInPoly(Vector2[] v, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
                if ((v[i].y > p.y) != (v[j].y > p.y) && p.x < (v[j].x - v[i].x) * (p.y - v[i].y) / (v[j].y - v[i].y) + v[i].x) inside = !inside;
            return inside;
        }
        public static bool Overlaps(Collider2D a, Collider2D b) { return AabbOf(a).Overlaps(AabbOf(b)); }

        // ------------------------------------------------------------- registry
        sealed class Entry
        {
            public Collider2D c;
            public Transform tr;
            public Rigidbody2D rb;
            public Aabb box;
            public int layer;
            public uint layerBit;
            public byte physMask;
            public int lastAabbStamp;
            public float sortedX;
        }
        static readonly List<Entry> entries = new List<Entry>();
        static readonly List<Entry> staticEntries = new List<Entry>();
        static readonly List<Entry> dynamicEntries = new List<Entry>();
        static bool entriesOrdered;
        static readonly List<Entry> entryPool = new List<Entry>();   // reused every step (M5: no per-step garbage)
        static readonly List<Rigidbody2D> bodies = new List<Rigidbody2D>();
        sealed class MaskEntries
        {
            public int version = -1;
            public int prefixVersion = -1;
            public readonly List<Entry> items = new List<Entry>();
            public readonly List<Entry> wide = new List<Entry>();
            public readonly List<Entry> narrow = new List<Entry>();
            public float[] narrowPrefixMaxX1 = new float[0];
        }
        static readonly Dictionary<int, MaskEntries> maskEntries = new Dictionary<int, MaskEntries>();
        static readonly MaskEntries allMaskEntries = new MaskEntries();
        static int queryOrderVersion;
        static int boundsVersion;
        static int s_StructureVersion = 1;
        static int lastStructureVersion = -1;
        static bool s_StaticMoved = true;
        public static void MarkStructureDirty() { unchecked { s_StructureVersion++; } }
        public static void MarkStaticColliderMoved() { s_StaticMoved = true; }

        static void RefreshMaskPartitions(MaskEntries me)
        {
            me.wide.Clear();
            me.narrow.Clear();
            var list = me.items;
            int n = list.Count;
            for (int i = 0; i < n; i++)
            {
                var e = list[i];
                float x0 = e.box.x0, x1 = e.box.x1;
                if (float.IsNaN(x0) || float.IsNaN(x1) || (x1 - x0) > 8f) me.wide.Add(e);
                else me.narrow.Add(e);
            }
            int nn = me.narrow.Count;
            if (me.narrowPrefixMaxX1.Length < nn) me.narrowPrefixMaxX1 = new float[Math.Max(64, nn * 2)];
            float mx = float.NegativeInfinity;
            var pref = me.narrowPrefixMaxX1;
            for (int i = 0; i < nn; i++)
            {
                float x1 = me.narrow[i].box.x1;
                if (x1 > mx) mx = x1;
                pref[i] = mx;
            }
        }

        static int LowerBoundMaxX1(float[] prefix, int n, float minX)
        {
            int lo = 0, hi = n;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (prefix[mid] < minX) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        static MaskEntries MaskDataFor(int mask)
        {
            if (mask == -1)
            {
                if (allMaskEntries.version != queryOrderVersion)
                {
                    allMaskEntries.items.Clear();
                    allMaskEntries.items.AddRange(entries);
                    allMaskEntries.version = queryOrderVersion;
                    allMaskEntries.prefixVersion = -1;
                }
                if (allMaskEntries.prefixVersion != boundsVersion)
                {
                    RefreshMaskPartitions(allMaskEntries);
                    allMaskEntries.prefixVersion = boundsVersion;
                }
                return allMaskEntries;
            }
            MaskEntries filtered;
            if (!maskEntries.TryGetValue(mask, out filtered))
            {
                // The game repeats a small set of masks. Unusual/adversarial masks retain
                // the ordinary scan rather than growing an unbounded cache.
                if (maskEntries.Count >= 32) return MaskDataFor(-1);
                filtered = new MaskEntries(); maskEntries.Add(mask, filtered);
            }
            if (filtered.version != queryOrderVersion)
            {
                filtered.items.Clear();
                int n = entries.Count;
                uint umask = (uint)mask;
                for (int i = 0; i < n; i++)
                {
                    var e = entries[i];
                    if ((e.layerBit & umask) != 0) filtered.items.Add(e);
                }
                filtered.version = queryOrderVersion;
                filtered.prefixVersion = -1;
            }
            if (filtered.prefixVersion != boundsVersion)
            {
                RefreshMaskPartitions(filtered);
                filtered.prefixVersion = boundsVersion;
            }
            return filtered;
        }

        static List<Entry> EntriesForMask(int mask)
        {
            if (mask == -1) return entries;
            MaskEntries filtered;
            if (!maskEntries.TryGetValue(mask, out filtered))
            {
                if (maskEntries.Count >= 32) return entries;
                filtered = new MaskEntries(); maskEntries.Add(mask, filtered);
            }
            if (filtered.version != queryOrderVersion)
            {
                filtered.items.Clear();
                int n = entries.Count;
                uint umask = (uint)mask;
                for (int i = 0; i < n; i++)
                {
                    var e = entries[i];
                    if ((e.layerBit & umask) != 0) filtered.items.Add(e);
                }
                filtered.version = queryOrderVersion;
                filtered.prefixVersion = -1;
            }
            return filtered.items;
        }

        static readonly Comparison<Entry> s_EntryComparison = (a, b) => a.box.x0.CompareTo(b.box.x0);

        static void InsertionSortEntries(List<Entry> list)
        {
            int n = list.Count;
            for (int i = 1; i < n; i++)
            {
                var cur = list[i];
                float cx = cur.box.x0;
                int j = i - 1;
                if (list[j].box.x0 <= cx) continue;
                while (j >= 0 && list[j].box.x0 > cx) { list[j + 1] = list[j]; j--; }
                list[j + 1] = cur;
            }
        }

        static void Gather()
        {
            bool sameStructure = (lastStructureVersion == s_StructureVersion);
            bool anyMoved = false;
            bool hasNaN = false;
            int gatherCount;

            if (sameStructure)
            {
                if (s_StaticMoved)
                {
                    int sn = staticEntries.Count;
                    bool staticMoved = false;
                    for (int i = 0; i < sn; i++)
                    {
                        var e = staticEntries[i];
                        var tr = e.tr;
                        if (tr == null || tr.c_WorldDirty || e.lastAabbStamp != tr.m_Stamp || e.c.m_AabbStamp != tr.m_Stamp)
                        {
                            e.box = AabbOf(e.c);
                            e.lastAabbStamp = e.c.m_AabbStamp;
                            staticMoved = true;
                            anyMoved = true;
                            if (float.IsNaN(e.box.x0)) hasNaN = true;
                        }
                        if (tr != null) tr.m_HasStaticCollider = true;
                    }
                    s_StaticMoved = false;
                    if (staticMoved && !hasNaN) InsertionSortEntries(staticEntries);
                }
                int dn = dynamicEntries.Count;
                bool dynMoved = false;
                for (int i = 0; i < dn; i++)
                {
                    var e = dynamicEntries[i];
                    var tr = e.tr;
                    if (tr == null || tr.c_WorldDirty || e.lastAabbStamp != tr.m_Stamp || e.c.m_AabbStamp != tr.m_Stamp)
                    {
                        e.box = AabbOf(e.c);
                        e.lastAabbStamp = e.c.m_AabbStamp;
                        dynMoved = true;
                        anyMoved = true;
                        if (float.IsNaN(e.box.x0)) hasNaN = true;
                    }
                }
                gatherCount = staticEntries.Count + dn;
                if (!anyMoved && entries.Count == gatherCount)
                {
                    entriesOrdered = true;
                    return;
                }
                if (!hasNaN)
                {
                    if (dynMoved) InsertionSortEntries(dynamicEntries);
                    // Linear O(N) merge of pre-sorted staticEntries + dynamicEntries into entries.
                    // Static-static ties already match the framework sort order from structure build.
                    int sn = staticEntries.Count;
                    bool orderChanged = entries.Count != gatherCount;
                    if (entries.Count < gatherCount)
                    {
                        entries.Clear();
                        for (int k = 0; k < gatherCount; k++) entries.Add(null);
                    }
                    else if (entries.Count > gatherCount) entries.RemoveRange(gatherCount, entries.Count - gatherCount);
                    int si = 0, di = 0, outIdx = 0;
                    bool dynTie = false;
                    while (si < sn && di < dn)
                    {
                        var se = staticEntries[si];
                        var de = dynamicEntries[di];
                        Entry pick;
                        if (se.box.x0 < de.box.x0) { pick = se; si++; }
                        else if (de.box.x0 < se.box.x0) { pick = de; di++; }
                        else { dynTie = true; pick = se; si++; }
                        if (!ReferenceEquals(entries[outIdx], pick)) { entries[outIdx] = pick; orderChanged = true; }
                        outIdx++;
                    }
                    while (si < sn)
                    {
                        var pick = staticEntries[si++];
                        if (!ReferenceEquals(entries[outIdx], pick)) { entries[outIdx] = pick; orderChanged = true; }
                        outIdx++;
                    }
                    while (di < dn)
                    {
                        var pick = dynamicEntries[di++];
                        if (!ReferenceEquals(entries[outIdx], pick)) { entries[outIdx] = pick; orderChanged = true; }
                        outIdx++;
                    }
                    if (!dynTie)
                    {
                        if (orderChanged) queryOrderVersion++;
                        boundsVersion++;
                        entriesOrdered = true;
                        return;
                    }
                }
                // Fall back to exact framework sort only if NaN or a dynamic entry tied a static x0.
                entries.Clear();
                for (int i = 0; i < gatherCount; i++) entries.Add(entryPool[i]);
                entries.Sort(s_EntryComparison);
                queryOrderVersion++;
                boundsVersion++;
                entriesOrdered = true;
                return;
            }

            // Full structure rebuild (collider/rigidbody added, removed, enabled, or layer changed).
            gatherCount = 0;
            int liveBodyCount = 0;
            int pass = GameObject.NewPass();
            var cols = Collider2D.s_All;
            int colCount = cols.Count;
            staticEntries.Clear();
            dynamicEntries.Clear();
            for (int i = 0; i < colCount; i++)
            {
                var c = cols[i];
                if (c == null || c.m_Destroyed || !c.m_Enabled) continue;
                var g = c.m_GameObject;
                if (g == null || g.m_Destroyed || !g.ActiveInPass(pass)) continue;
                if (entryPool.Count == gatherCount) entryPool.Add(new Entry());
                var e = entryPool[gatherCount++];
                var tr = g.m_Transform;
                if (!ReferenceEquals(e.c, c)) { e.c = c; e.tr = tr; e.lastAabbStamp = int.MinValue; }
                var attached = BodyOf(c, pass);
                e.rb = attached;
                byte pm = g.PhysicsMask;
                if (attached != null && !ReferenceEquals(attached.m_GameObject, g) && attached.m_GameObject != null)
                    pm |= attached.m_GameObject.PhysicsMask;
                e.physMask = pm;
                e.box = AabbOf(c);
                e.lastAabbStamp = c.m_AabbStamp;
                int gl = g.m_Layer;
                if (e.layer != gl) { e.layer = gl; e.layerBit = 1u << (gl & 31); }
                else if (e.layerBit == 0) e.layerBit = 1u << (gl & 31);
                if (float.IsNaN(e.box.x0)) hasNaN = true;
                if (attached == null && tr != null)
                {
                    tr.m_HasStaticCollider = true;
                    staticEntries.Add(e);
                }
                else
                {
                    dynamicEntries.Add(e);
                }
            }
            var bds = Rigidbody2D.s_All;
            int bdCount = bds.Count;
            for (int i = 0; i < bdCount; i++)
            {
                var rb = bds[i];
                if (rb == null || rb.m_Destroyed || !rb.m_Simulated) continue;
                var g = rb.m_GameObject;
                if (g == null || g.m_Destroyed || !g.ActiveInPass(pass)) continue;
                if (liveBodyCount == bodies.Count) bodies.Add(rb);
                else if (!ReferenceEquals(bodies[liveBodyCount], rb)) bodies[liveBodyCount] = rb;
                liveBodyCount++;
            }
            if (liveBodyCount < bodies.Count) bodies.RemoveRange(liveBodyCount, bodies.Count - liveBodyCount);
            lastStructureVersion = s_StructureVersion;
            s_StaticMoved = false;

            entries.Clear();
            for (int i = 0; i < gatherCount; i++) entries.Add(entryPool[i]);
            entries.Sort(s_EntryComparison);
            // Keep staticEntries and dynamicEntries pre-sorted for fast O(N) merges on subsequent steps.
            staticEntries.Clear();
            dynamicEntries.Clear();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                e.sortedX = e.box.x0;
                if (e.rb == null && e.tr != null) staticEntries.Add(e);
                else dynamicEntries.Add(e);
            }
            queryOrderVersion++;
            boundsVersion++;
            entriesOrdered = true;
        }

        static Rigidbody2D BodyOf(Collider2D c, int pass)
        {
            var rb = c.attachedRigidbody;
            if (rb != null && rb.gameObject.ActiveInPass(pass)) return rb;
            return null;
        }

        // --------------------------------------------------------------- stepping
        struct PairKey : IEquatable<PairKey>
        {
            public Collider2D a, b;
            public bool Equals(PairKey o) { return ReferenceEquals(a, o.a) && ReferenceEquals(b, o.b); }
            public override int GetHashCode() { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a) * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b); }
        }
        static HashSet<PairKey> triggersPrev = new HashSet<PairKey>(), triggersNow = new HashSet<PairKey>();
        static HashSet<PairKey> contactsPrev = new HashSet<PairKey>(), contactsNow = new HashSet<PairKey>();
        static readonly Dictionary<PairKey, Collision2D> contactInfo = new Dictionary<PairKey, Collision2D>();
        static int[] nextBodyEntry = new int[0];
        struct HingeContact { public Entry a, b; }
        static readonly List<HingeContact> hingeContacts = new List<HingeContact>();

        public static void Step()
        {
            Steps++;
            float dt = Time.fixedDeltaTime;
            long pt = Prof.Level > 1 ? Prof.Now() : 0;
            // integrate
            PouchPhysics.Prepare(bodies);
            PouchPhysics.Step(dt);
            HingePhysics.Prepare();
            int bCount = bodies.Count;
            for (int i = 0; i < bCount; i++)
            {
                var rb = bodies[i];
                if (rb == null || rb.m_Destroyed || rb.m_BodyType == 2) continue;
                if (PouchPhysics.Owns(rb)) continue;
                HingePhysics.BeforeIntegrate(rb);
                if (rb.m_BodyType == 0)
                {
                    rb.m_Velocity += Gravity * rb.m_GravityScale * dt;
                    rb.m_Velocity *= 1f / (1f + dt * rb.m_Drag);
                    rb.m_AngularVelocity *= 1f / (1f + dt * rb.m_AngularDrag);
                    TargetJoints(rb, dt);
                }
                var v = rb.m_Velocity;
                if ((rb.m_Constraints & RigidbodyConstraints2D.FreezePositionX) != 0) v.x = 0;
                if ((rb.m_Constraints & RigidbodyConstraints2D.FreezePositionY) != 0) v.y = 0;
                if (v.x != 0 || v.y != 0)
                {
                    var t = rb.transform; var p = t.position;
                    t.position = new Vector3(p.x + v.x * dt, p.y + v.y * dt, p.z);
                }
                if (rb.m_AngularVelocity != 0 && (rb.m_Constraints & RigidbodyConstraints2D.FreezeRotation) == 0)
                {
                    var t = rb.transform;
                    if (rb.m_CenterOfMass.x == 0f && rb.m_CenterOfMass.y == 0f)
                        t.Rotate(0, 0, rb.m_AngularVelocity * dt);
                    else
                    {
                        // Rigid-body rotation pivots around worldCenterOfMass, not transform.position.
                        Vector2 com = rb.worldCenterOfMass;
                        t.Rotate(0, 0, rb.m_AngularVelocity * dt);
                        Vector2 newCom = rb.worldCenterOfMass;
                        var p = t.position;
                        t.position = new Vector3(p.x + (com.x - newCom.x), p.y + (com.y - newCom.y), p.z);
                    }
                }
                HingePhysics.AfterIntegrate(rb);
            }
            HingePhysics.FinishIntegrate();
            if (Prof.Level > 1) pt = Prof.Add("  physics integrate", pt);
            Gather();
            if (Prof.Level > 1) pt = Prof.Add("  physics gather", pt);
            triggersNow.Clear(); contactsNow.Clear();
            hingeContacts.Clear();
            PouchPhysics.Contacts();
            int entryCount = entries.Count;
            if (nextBodyEntry.Length <= entryCount) nextBodyEntry = new int[Math.Max(64, (entryCount + 1) * 2)];
            nextBodyEntry[entryCount] = entryCount;
            for (int i = entryCount - 1; i >= 0; i--)
                nextBodyEntry[i] = entries[i].rb != null ? i : nextBodyEntry[i + 1];
            // sweep-and-prune on x
            for (int i = 0; i < entryCount; i++)
            {
                var A = entries[i];
                bool staticA = A.rb == null;
                uint maskA = layerMatrix[A.layer & 31];
                bool trigA = A.c.m_IsTrigger;
                byte pmA = A.physMask;
                for (int j = staticA ? nextBodyEntry[i + 1] : i + 1; j < entryCount; j = staticA ? nextBodyEntry[j + 1] : j + 1)
                {
                    var B = entries[j];
                    if (B.box.x0 > A.box.x1) break;
                    if ((maskA & B.layerBit) == 0) continue;
                    if (A.box.y0 > B.box.y1 || A.box.y1 < B.box.y0 || A.box.x0 > B.box.x1) continue;
                    if (A.rb != null && ReferenceEquals(A.rb, B.rb)) continue;   // same body
                    if (HingePhysics.SuppressCollision(A.rb, B.rb)) continue;
                    if (PouchPhysics.Handles(A.c, B.c)) continue;
                    if (trigA || B.c.m_IsTrigger)
                    {
                        if (((pmA | B.physMask) & 7) == 0) continue;
                        if (A.c is EdgeCollider2D || B.c is EdgeCollider2D)
                        { if (!EdgeTouch(A, B)) continue; }
                        else if (A.c is PolygonCollider2D || B.c is PolygonCollider2D)
                        { if (!PolygonTouch(A, B)) continue; }
                        triggersNow.Add(Key(A.c, B.c));
                        continue;
                    }
                    bool horiz;
                    bool hit = Resolve(A, B, ((pmA | B.physMask) & 56) != 0, out horiz);
                    if (hit && (HingePhysics.ContainsBody(A.rb) || HingePhysics.ContainsBody(B.rb)))
                        hingeContacts.Add(new HingeContact { a = A, b = B });
                }
            }
            if (Prof.Level > 1) pt = Prof.Add("  physics pairs", pt);
            HingePhysics.Solve();
            // Ground contacts and axle constraints must support the same assembly. Revisit
            // only contacts involving a hinge body; unrelated collision work is unchanged.
            if (hingeContacts.Count > 0)
            {
                for (int iteration = 0; iteration < 12; iteration++)
                {
                    for (int ci = 0; ci < hingeContacts.Count; ci++)
                    {
                        var contact = hingeContacts[ci];
                        contact.a.box = AabbOf(contact.a.c); contact.b.box = AabbOf(contact.b.c);
                        bool unusedHoriz;
                        Resolve(contact.a, contact.b, false, out unusedHoriz);
                    }
                    HingePhysics.Solve(4, 4);
                }
            }
            // Resolve and Dispatch callbacks can move colliders before the next query;
            // mark entries unordered so EnsureGathered refreshes dynamic AABBs once.
            entriesOrdered = false;
            boundsVersion++;
            Dispatch();
            if (Prof.Level > 1) Prof.Add("  physics messages", pt);
        }

        static PairKey Key(Collider2D a, Collider2D b)
        {
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a) <= System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b)
                ? new PairKey { a = a, b = b } : new PairKey { a = b, b = a };
        }

        internal static void PouchContact(Collider2D a, Collider2D b, Vector2 p, Vector2 normal)
        {
            if (a.isTrigger || b.isTrigger) { triggersNow.Add(Key(a,b)); return; }
            var key = Key(a, b); contactsNow.Add(key);
            var ar = a.attachedRigidbody; var br = b.attachedRigidbody;
            contactInfo[key] = new Collision2D { m_RelVel = (ar != null ? ar.velocity : Vector2.zero) - (br != null ? br.velocity : Vector2.zero),
                m_Contacts = new[] { new ContactPoint2D { m_Point = p, m_Normal = normal } } };
        }

        static bool EdgeTouch(Entry A, Entry B)
        {
            var e = A.c as EdgeCollider2D != null ? A : B; var o = ReferenceEquals(e, A) ? B : A;
            float x = (o.box.x0 + o.box.x1) / 2f, y = EdgeY((EdgeCollider2D)e.c, x);
            return !float.IsNaN(y) && o.box.y0 <= y && o.box.y1 >= y;
        }
        static float EdgeY(EdgeCollider2D e, float x)
        {
            var t = e.transform;
            if (t != null) t.UpdateWorld();
            int stamp = t != null ? t.m_Stamp : 0;
            if (e.m_WorldPointsStamp != stamp || e.m_WorldPoints == null)
            {
                var m = t != null ? t.localToWorldMatrix : Matrix4x4.identity;
                var pts = e.m_Points;
                if (e.m_WorldPoints == null || e.m_WorldPoints.Length != pts.Length)
                    e.m_WorldPoints = new Vector2[pts.Length];
                for (int i = 0; i < pts.Length; i++)
                    e.m_WorldPoints[i] = m.MultiplyPoint3x4(pts[i] + e.m_Offset);
                e.m_WorldPointsStamp = stamp;
            }
            var wpts = e.m_WorldPoints;
            for (int i = 0; i + 1 < wpts.Length; i++)
            {
                var a = wpts[i]; var b = wpts[i + 1];
                float lo = Mathf.Min(a.x, b.x), hi = Mathf.Max(a.x, b.x);
                if (x >= lo && x <= hi) return Mathf.Abs(b.x - a.x) < 1e-6f ? Mathf.Max(a.y, b.y) : a.y + (b.y - a.y) * (x - a.x) / (b.x - a.x);
            }
            return float.NaN;
        }

        static void UpdatePolygonWorldPaths(PolygonCollider2D poly)
        {
            var t = poly.transform;
            if (t != null) t.UpdateWorld();
            int stamp = t != null ? t.m_Stamp : 0;
            if (poly.m_WorldPathsStamp != stamp || poly.m_WorldPaths == null)
            {
                var m = t != null ? t.localToWorldMatrix : Matrix4x4.identity;
                int pCount = poly.m_Paths.Count;
                if (poly.m_WorldPaths == null || poly.m_WorldPaths.Length != pCount)
                {
                    poly.m_WorldPaths = new Vector2[pCount][];
                    poly.m_WorldPathSigns = new float[pCount];
                }
                for (int pi = 0; pi < pCount; pi++)
                {
                    var lp = poly.m_Paths[pi];
                    int len = lp.Length;
                    if (poly.m_WorldPaths[pi] == null || poly.m_WorldPaths[pi].Length != len)
                        poly.m_WorldPaths[pi] = new Vector2[len];
                    for (int i = 0; i < len; i++)
                        poly.m_WorldPaths[pi][i] = m.MultiplyPoint3x4(lp[i] + poly.m_Offset);

                    float area = 0f;
                    for (int i = 0; i < len; i++)
                    {
                        var a = poly.m_WorldPaths[pi][i];
                        var b = poly.m_WorldPaths[pi][(i + 1) % len];
                        area += a.x * b.y - b.x * a.y;
                    }
                    poly.m_WorldPathSigns[pi] = area < 0f ? 1f : -1f;
                }
                poly.m_WorldPathsStamp = stamp;
            }
        }

        static bool PolygonResolve(PolygonCollider2D poly, Entry dyn, out Vector2 bestN, out float bestPen)
        {
            bestN = Vector2.zero;
            bestPen = 0f;
            UpdatePolygonWorldPaths(poly);

            float cx = (dyn.box.x0 + dyn.box.x1) * 0.5f;
            float cy = (dyn.box.y0 + dyn.box.y1) * 0.5f;
            float r = Mathf.Min(dyn.box.x1 - dyn.box.x0, dyn.box.y1 - dyn.box.y0) * 0.5f;

            var paths = poly.m_WorldPaths;
            if (paths == null) return false;
            for (int pi = 0; pi < paths.Length; pi++)
            {
                var wpts = paths[pi];
                int len = wpts.Length;
                if (len < 2) continue;
                float sign = (poly.m_WorldPathSigns != null && pi < poly.m_WorldPathSigns.Length) ? poly.m_WorldPathSigns[pi] : 1f;
                for (int i = 0; i < len; i++)
                {
                    var p1 = wpts[i];
                    var p2 = wpts[(i + 1) % len];
                    float dx = p2.x - p1.x, dy = p2.y - p1.y;
                    float l2 = dx * dx + dy * dy;
                    if (l2 < 1e-6f) continue;
                    float segT = Mathf.Clamp01(((cx - p1.x) * dx + (cy - p1.y) * dy) / l2);
                    float qx = p1.x + segT * dx;
                    float qy = p1.y + segT * dy;
                    float diffX = cx - qx, diffY = cy - qy;
                    float distSq = diffX * diffX + diffY * diffY;
                    if (distSq > (r * 1.5f) * (r * 1.5f)) continue;

                    float invL = 1f / Mathf.Sqrt(l2);
                    float nx = -dy * invL * sign, ny = dx * invL * sign;
                    float s = diffX * nx + diffY * ny;
                    if (s < r && s >= -0.2f)
                    {
                        float pen = r - s;
                        if (pen > bestPen)
                        {
                            bestPen = pen;
                            bestN = new Vector2(nx, ny);
                        }
                    }
                }
            }
            return bestPen > 0f;
        }

        static bool PolygonTouch(Entry a, Entry b)
        {
            var pEntry = a.c is PolygonCollider2D ? a : b;
            var oEntry = ReferenceEquals(pEntry, a) ? b : a;
            var poly = (PolygonCollider2D)pEntry.c;
            UpdatePolygonWorldPaths(poly);
            var paths = poly.m_WorldPaths;
            if (paths == null || paths.Length == 0) return false;

            var oPoly = oEntry.c as PolygonCollider2D;
            if (oPoly != null)
            {
                UpdatePolygonWorldPaths(oPoly);
                var oPaths = oPoly.m_WorldPaths;
                if (oPaths != null)
                {
                    for (int pi = 0; pi < oPaths.Length; pi++)
                    {
                        var opt = oPaths[pi];
                        for (int i = 0; i < opt.Length; i++)
                            if (PointInPolygon(opt[i], paths)) return true;
                    }
                    for (int pi = 0; pi < paths.Length; pi++)
                    {
                        var pt = paths[pi];
                        for (int i = 0; i < pt.Length; i++)
                            if (PointInPolygon(pt[i], oPaths)) return true;
                    }
                    // Thin, rotated polygons can have overlapping bounding circles while their
                    // actual outlines are disjoint. Test crossing edges, then stop; do not fall
                    // through to the circle approximation used for non-polygon shapes.
                    foreach (var ap in paths) foreach (var bp in oPaths)
                        for (int i = 0; i < ap.Length; i++) for (int j = 0; j < bp.Length; j++)
                            if (SegmentsTouch(ap[i], ap[(i + 1) % ap.Length], bp[j], bp[(j + 1) % bp.Length])) return true;
                }
                return false;
            }

            float cx = (oEntry.box.x0 + oEntry.box.x1) * 0.5f;
            float cy = (oEntry.box.y0 + oEntry.box.y1) * 0.5f;
            if (PointInPolygon(new Vector2(cx, cy), paths)) return true;

            float r = Mathf.Min(oEntry.box.x1 - oEntry.box.x0, oEntry.box.y1 - oEntry.box.y0) * 0.5f;
            float rSq = r * r;
            for (int pi = 0; pi < paths.Length; pi++)
            {
                var wpts = paths[pi];
                int len = wpts.Length;
                if (len < 2) continue;
                for (int i = 0; i < len; i++)
                {
                    var p1 = wpts[i];
                    var p2 = wpts[(i + 1) % len];
                    float dx = p2.x - p1.x, dy = p2.y - p1.y;
                    float l2 = dx * dx + dy * dy;
                    if (l2 < 1e-6f) continue;
                    float segT = Mathf.Clamp01(((cx - p1.x) * dx + (cy - p1.y) * dy) / l2);
                    float qx = p1.x + segT * dx - cx;
                    float qy = p1.y + segT * dy - cy;
                    if (qx * qx + qy * qy <= rSq) return true;
                }
            }
            return false;
        }

        static bool SegmentsTouch(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            if (Mathf.Max(a.x,b.x) < Mathf.Min(c.x,d.x) || Mathf.Max(c.x,d.x) < Mathf.Min(a.x,b.x) ||
                Mathf.Max(a.y,b.y) < Mathf.Min(c.y,d.y) || Mathf.Max(c.y,d.y) < Mathf.Min(a.y,b.y)) return false;
            float ac = (b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x), ad = (b.x-a.x)*(d.y-a.y)-(b.y-a.y)*(d.x-a.x);
            float ca = (d.x-c.x)*(a.y-c.y)-(d.y-c.y)*(a.x-c.x), cb = (d.x-c.x)*(b.y-c.y)-(d.y-c.y)*(b.x-c.x);
            return ((ac <= 0 && ad >= 0) || (ad <= 0 && ac >= 0)) && ((ca <= 0 && cb >= 0) || (cb <= 0 && ca >= 0));
        }

        static bool PointInPolygon(Vector2 p, Vector2[][] paths)
        {
            if (paths == null) return false;
            for (int pi = 0; pi < paths.Length; pi++)
            {
                var v = paths[pi];
                if (v == null || v.Length < 3) continue;
                bool inside = false;
                for (int i = 0, j = v.Length - 1; i < v.Length; j = i++)
                {
                    if (((v[i].y > p.y) != (v[j].y > p.y)) &&
                        (p.x < (v[j].x - v[i].x) * (p.y - v[i].y) / (v[j].y - v[i].y) + v[i].x))
                        inside = !inside;
                }
                if (inside) return true;
            }
            return false;
        }

        static bool Resolve(Entry A, Entry B, bool recordContact, out bool movedHorizontal)
        {
            movedHorizontal = false;
            bool aDyn = A.rb != null && A.rb.m_BodyType == 0, bDyn = B.rb != null && B.rb.m_BodyType == 0;
            if (!aDyn && !bDyn) return false;   // kinematic/static contacts produce no response
            Entry dyn = aDyn ? A : B, other = aDyn ? B : A;
            if (aDyn && bDyn)
            {   // dynamic vs dynamic: report only (no response), with a contact at the overlap centre
                if (recordContact)
                {
                    var kk = Key(A.c, B.c); contactsNow.Add(kk);
                    float cx = (Mathf.Max(A.box.x0, B.box.x0) + Mathf.Min(A.box.x1, B.box.x1)) / 2f, cy = (Mathf.Max(A.box.y0, B.box.y0) + Mathf.Min(A.box.y1, B.box.y1)) / 2f;
                    var cc = new Collision2D { m_RelVel = A.rb.m_Velocity - B.rb.m_Velocity };
                    cc.m_Contacts = new[] { new ContactPoint2D { m_Point = new Vector2(cx, cy), m_Normal = (A.box.x0 + A.box.x1) < (B.box.x0 + B.box.x1) ? Vector2.left : Vector2.right } };
                    contactInfo[kk] = cc;
                }

                // Debris / bag coins stacking
                float rA = Mathf.Min(A.box.x1 - A.box.x0, A.box.y1 - A.box.y0) * 0.5f;
                float rB = Mathf.Min(B.box.x1 - B.box.x0, B.box.y1 - B.box.y0) * 0.5f;
                if (rA < 0.25f && rB < 0.25f)
                {
                    float ax = (A.box.x0 + A.box.x1) * 0.5f, ay = (A.box.y0 + A.box.y1) * 0.5f;
                    float bx = (B.box.x0 + B.box.x1) * 0.5f, by = (B.box.y0 + B.box.y1) * 0.5f;
                    float ddx = bx - ax, ddy = by - ay;
                    float dsq = ddx * ddx + ddy * ddy;
                    float req = rA + rB;
                    if (dsq < req * req && dsq > 1e-6f)
                    {
                        float dist = Mathf.Sqrt(dsq);
                        float dpen = (req - dist) * 0.5f;
                        float dnx = ddx / dist, dny = ddy / dist;
                        var tA = A.rb.transform; var pA = tA.position;
                        tA.position = new Vector3(pA.x - dnx * dpen, pA.y - dny * dpen, pA.z);
                        A.box.x0 -= dnx * dpen; A.box.x1 -= dnx * dpen; A.box.y0 -= dny * dpen; A.box.y1 -= dny * dpen;
                        A.rb.m_Velocity *= 0.8f;

                        var tB = B.rb.transform; var pB = tB.position;
                        tB.position = new Vector3(pB.x + dnx * dpen, pB.y + dny * dpen, pB.z);
                        B.box.x0 += dnx * dpen; B.box.x1 += dnx * dpen; B.box.y0 += dny * dpen; B.box.y1 += dny * dpen;
                        B.rb.m_Velocity *= 0.8f;
                        if (dnx != 0f) movedHorizontal = true;
                    }
                }
                return true;
            }
            Vector2 n; float pen;
            if (other.c is EdgeCollider2D)
            {
                float x = (dyn.box.x0 + dyn.box.x1) / 2f, y = EdgeY((EdgeCollider2D)other.c, x);
                if (float.IsNaN(y) || dyn.box.y0 > y || dyn.box.y1 < y) return false;
                n = Vector2.up; pen = y - dyn.box.y0;
                if (pen > (dyn.box.y1 - dyn.box.y0) * 0.75f + 0.25f) return false;  // deep: started below the ground
            }
            else if (other.c is PolygonCollider2D)
            {
                if (!PolygonResolve((PolygonCollider2D)other.c, dyn, out n, out pen)) return false;
            }
            else
            {
                float px = Mathf.Min(dyn.box.x1 - other.box.x0, other.box.x1 - dyn.box.x0);
                float py = Mathf.Min(dyn.box.y1 - other.box.y0, other.box.y1 - dyn.box.y0);
                if (px < py) { pen = px; n = (dyn.box.x0 + dyn.box.x1) < (other.box.x0 + other.box.x1) ? Vector2.left : Vector2.right; }
                else { pen = py; n = (dyn.box.y0 + dyn.box.y1) < (other.box.y0 + other.box.y1) ? Vector2.down : Vector2.up; }
            }
            var rb = dyn.rb; var t = rb.transform; var p = t.position;
            t.position = new Vector3(p.x + n.x * pen, p.y + n.y * pen, p.z);
            dyn.box.x0 += n.x * pen; dyn.box.x1 += n.x * pen; dyn.box.y0 += n.y * pen; dyn.box.y1 += n.y * pen;
            if (n.x != 0f && pen != 0f) movedHorizontal = true;
            float vn = Vector2.Dot(rb.m_Velocity, n);
            var relVel = rb.m_Velocity;
            if (vn < 0f)
            {
                float bounce = Mathf.Max(Bounce(dyn.c), Bounce(other.c));
                rb.m_Velocity -= (1f + bounce) * vn * n;
                // friction on the tangent
                var tan = new Vector2(-n.y, n.x); float vt = Vector2.Dot(rb.m_Velocity, tan);
                float fr = Mathf.Sqrt(Friction(dyn.c) * Friction(other.c));
                rb.m_Velocity -= tan * vt * Mathf.Clamp01(fr * 0.5f);
                if (n.y > 0.5f) rb.m_AngularVelocity *= 0.8f;
            }
            if (recordContact)
            {
                var k = Key(A.c, B.c);
                contactsNow.Add(k);
                var col = new Collision2D { m_RelVel = relVel };
                col.m_Contacts = new[] { new ContactPoint2D { m_Point = new Vector2((dyn.box.x0 + dyn.box.x1) / 2, n.y > 0 ? dyn.box.y0 : dyn.box.y1), m_Normal = n } };
                contactInfo[k] = col;
            }
            return true;
        }
        static float Bounce(Collider2D c) { var m = c.m_Material; return m != null ? m.m_Bounciness : 0f; }
        static float Friction(Collider2D c) { var m = c.m_Material; return m != null ? m.m_Friction : 0.4f; }

        static void TargetJoints(Rigidbody2D rb, float dt)
        {
            foreach (var comp in rb.gameObject.m_Components)
            {
                var tj = comp as TargetJoint2D;
                if (tj == null || !tj.m_Enabled) continue;
                Vector2 anchorW = rb.transform.TransformPoint(tj.m_Anchor);
                float w = 2f * Mathf.PI * tj.m_Frequency;
                Vector2 accel = (tj.m_Target - anchorW) * (w * w) - rb.m_Velocity * (2f * tj.m_Damping * w);
                float maxA = tj.m_MaxForce / rb.m_Mass;
                if (accel.magnitude > maxA) accel = accel.normalized * maxA;
                rb.m_Velocity += accel * dt;
            }
        }

        // -------------------------------------------------------------- messages
        static void Dispatch()
        {
            foreach (var k in triggersNow)
            {
                bool stay = triggersPrev.Contains(k);
                Send(k, stay ? (byte)2 : (byte)1, stay ? "OnTriggerStay2D" : "OnTriggerEnter2D", true);
            }
            foreach (var k in triggersPrev) if (!triggersNow.Contains(k)) Send(k, 4, "OnTriggerExit2D", true);
            foreach (var k in contactsNow)
            {
                bool stay = contactsPrev.Contains(k);
                Send(k, stay ? (byte)16 : (byte)8, stay ? "OnCollisionStay2D" : "OnCollisionEnter2D", false);
            }
            var t = triggersPrev; triggersPrev = triggersNow; triggersNow = t;
            var c = contactsPrev; contactsPrev = contactsNow; contactsNow = c;
            contactInfo.Clear();
        }

        static void Send(PairKey k, byte mask, string msg, bool trigger)
        {
            if (k.a == null || k.b == null || k.a.m_Destroyed || k.b.m_Destroyed) return;
            Deliver(k.a, k.b, mask, msg, trigger, k);
            Deliver(k.b, k.a, mask, msg, trigger, k);
        }
        static void Deliver(Collider2D self, Collider2D other, byte mask, string msg, bool trigger, PairKey k)
        {
            var go = self.gameObject;
            var rb = self.attachedRigidbody;
            var rbGo = (rb != null && rb.gameObject != go) ? rb.gameObject : null;
            if ((go == null || (go.PhysicsMask & mask) == 0) && (rbGo == null || (rbGo.PhysicsMask & mask) == 0)) return;

            object arg = other;
            if (!trigger)
            {
                Collision2D info; contactInfo.TryGetValue(k, out info);
                var col = new Collision2D { m_Collider = other, m_OtherCollider = self, m_Rigidbody = other.attachedRigidbody };
                if (info != null) { col.m_Contacts = info.m_Contacts; col.m_RelVel = info.m_RelVel; }
                if (col.m_Contacts.Length == 0)
                    col.m_Contacts = new[] { new ContactPoint2D { m_Point = (Vector2)self.transform.position, m_Normal = Vector2.up } };
                arg = col;
            }
            if (go != null) Notify(go, mask, msg, arg);
            if (rbGo != null) Notify(rbGo, mask, msg, arg);
        }
        static void Notify(GameObject go, byte mask, string msg, object arg)
        {
            if (go == null || go.m_Destroyed || (go.PhysicsMask & mask) == 0) return;
            var comps = go.m_Components;
            int count = comps.Count;
            for (int i = 0; i < count; i++)
            {
                var comp = comps[i];
                var mb = comp as MonoBehaviour;
                if (mb != null && !mb.m_Destroyed)
                {
                    var info = KNL.ScriptInfo.Of(mb.GetType());
                    if ((info.physicsMask & mask) != 0)
                    {
                        Func<object, object, object> inv = (mask == 1) ? info.InvokeTriggerEnter2D :
                                       (mask == 2) ? info.InvokeTriggerStay2D :
                                       (mask == 4) ? info.InvokeTriggerExit2D :
                                       (mask == 8) ? info.InvokeCollisionEnter2D :
                                       (mask == 16) ? info.InvokeCollisionStay2D : info.InvokeCollisionExit2D;
                        if (inv != null)
                        {
                            try { inv(mb, arg); }
                            catch (Exception e) { Lifecycle.Fail(mb, msg, e); }
                        }
                    }
                }
            }
        }

        public static void OnDestroyed(GameObject go) { PouchPhysics.OnDestroyed(go); }

        // ---------------------------------------------------------------- queries
        static IEnumerable<Entry> Live(int mask)
        {
            EnsureGathered();
            foreach (var e in EntriesForMask(mask))
                if (!e.c.m_Destroyed && ((1 << e.layer) & mask) != 0) yield return e;
        }
        static int gatheredFrame = -1;
        static void EnsureGathered()
        {
            if (entries.Count == 0 || Time.frameCount != gatheredFrame) { Gather(); gatheredFrame = Time.frameCount; }
        }
        public static void Invalidate() { gatheredFrame = -1; }

        public static List<Collider2D> QueryPoint(Vector2 p, int mask)
        {
            EnsureGathered();
            var result = new List<Collider2D>();
            var candidates = EntriesForMask(mask);
            uint umask = (uint)mask;
            int n = candidates.Count;
            for (int i = 0; i < n; i++)
            {
                var e = candidates[i];
                if (e.c.m_Destroyed || (e.layerBit & umask) == 0) continue;
                var tr = e.tr;
                if (tr != null && tr.c_Valid && !tr.c_WorldDirty && e.c.m_AabbStamp == tr.m_Stamp)
                {
                    var b = e.c.m_CachedAabb;
                    if (p.x < b.x0 || p.x > b.x1 || p.y < b.y0 || p.y > b.y1) continue;
                }
                if (ContainsPoint(e.c, p)) result.Add(e.c);
            }
            return result;
        }
        public static int QueryPointNonAlloc(Vector2 p, int mask, Collider2D[] result)
        {
            EnsureGathered(); int count = 0, capacity = result.Length;
            if (capacity == 0) return 0;
            var candidates = EntriesForMask(mask);
            uint umask = (uint)mask;
            int n = candidates.Count;
            for (int i = 0; i < n && count < capacity; i++)
            {
                var e = candidates[i];
                if (e.c.m_Destroyed || (e.layerBit & umask) == 0) continue;
                var tr = e.tr;
                if (tr != null && tr.c_Valid && !tr.c_WorldDirty && e.c.m_AabbStamp == tr.m_Stamp)
                {
                    var b = e.c.m_CachedAabb;
                    if (p.x < b.x0 || p.x > b.x1 || p.y < b.y0 || p.y > b.y1) continue;
                }
                if (ContainsPoint(e.c, p)) result[count++] = e.c;
            }
            return count;
        }
        public static List<Collider2D> QueryArea(Vector2 a, Vector2 b, int mask)
        {
            var q = new Aabb { x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x), y0 = Mathf.Min(a.y, b.y), y1 = Mathf.Max(a.y, b.y) };
            EnsureGathered(); var result = new List<Collider2D>();
            var md = MaskDataFor(mask);
            uint umask = (uint)mask;
            var wide = md.wide;
            for (int i = 0; i < wide.Count; i++)
            {
                var e = wide[i];
                if (!e.c.m_Destroyed && (e.layerBit & umask) != 0 && e.box.Overlaps(q)) result.Add(e.c);
            }
            var narrow = md.narrow;
            int n = narrow.Count;
            int start = entriesOrdered ? LowerBoundMaxX1(md.narrowPrefixMaxX1, n, q.x0) : 0;
            for (int i = start; i < n; i++)
            {
                var e = narrow[i];
                if (entriesOrdered && e.box.x0 > q.x1) break;
                if (!e.c.m_Destroyed && (e.layerBit & umask) != 0 && e.box.Overlaps(q)) result.Add(e.c);
            }
            return result;
        }
        public static int QueryAreaNonAlloc(Vector2 a, Vector2 b, int mask, Collider2D[] result)
        {
            var q = new Aabb { x0 = Mathf.Min(a.x, b.x), x1 = Mathf.Max(a.x, b.x), y0 = Mathf.Min(a.y, b.y), y1 = Mathf.Max(a.y, b.y) };
            EnsureGathered(); int count = 0, capacity = result.Length;
            if (capacity == 0) return 0;
            var md = MaskDataFor(mask);
            uint umask = (uint)mask;
            var wide = md.wide;
            for (int i = 0; i < wide.Count && count < capacity; i++)
            {
                var e = wide[i];
                if (!e.c.m_Destroyed && (e.layerBit & umask) != 0 && e.box.Overlaps(q)) result[count++] = e.c;
            }
            var narrow = md.narrow;
            int n = narrow.Count;
            int start = entriesOrdered ? LowerBoundMaxX1(md.narrowPrefixMaxX1, n, q.x0) : 0;
            for (int i = start; i < n && count < capacity; i++)
            {
                var e = narrow[i];
                if (entriesOrdered && e.box.x0 > q.x1) break;
                if (!e.c.m_Destroyed && (e.layerBit & umask) != 0 && e.box.Overlaps(q)) result[count++] = e.c;
            }
            return count;
        }
        public static List<Collider2D> QueryCircle(Vector2 c, float r, int mask)
        {
            EnsureGathered(); var result = new List<Collider2D>();
            var md = MaskDataFor(mask);
            uint umask = (uint)mask;
            float maxX = c.x + r, rSq = r * r;
            var wide = md.wide;
            for (int i = 0; i < wide.Count; i++)
            {
                var e = wide[i];
                if (e.c.m_Destroyed || (e.layerBit & umask) == 0) continue;
                float cx = Mathf.Clamp(c.x, e.box.x0, e.box.x1), cy = Mathf.Clamp(c.y, e.box.y0, e.box.y1);
                if ((cx - c.x) * (cx - c.x) + (cy - c.y) * (cy - c.y) <= rSq) result.Add(e.c);
            }
            var narrow = md.narrow;
            int n = narrow.Count;
            int start = entriesOrdered ? LowerBoundMaxX1(md.narrowPrefixMaxX1, n, c.x - r) : 0;
            for (int i = start; i < n; i++)
            {
                var e = narrow[i];
                if (entriesOrdered && e.box.x0 > maxX) break;
                if (e.c.m_Destroyed || (e.layerBit & umask) == 0) continue;
                float cx = Mathf.Clamp(c.x, e.box.x0, e.box.x1), cy = Mathf.Clamp(c.y, e.box.y0, e.box.y1);
                if ((cx - c.x) * (cx - c.x) + (cy - c.y) * (cy - c.y) <= rSq) result.Add(e.c);
            }
            return result;
        }
        public static List<RaycastHit2D> RayAll(Vector2 o, Vector2 d, float dist, int mask, float minDepth, float maxDepth)
        {
            var hits = new List<RaycastHit2D>();
            if (d.sqrMagnitude < 1e-12f) return hits;
            d = d.normalized;
            foreach (var e in Live(mask))
            {
                float z = e.c.transform.position.z;
                if (z < minDepth || z > maxDepth) continue;
                float t; Vector2 n;
                if (!RayBox(o, d, e.box, out t, out n) || t > dist) continue;
                hits.Add(new RaycastHit2D { m_Collider = e.c, m_Point = o + d * t, m_Normal = n, m_Distance = t, m_Fraction = float.IsInfinity(dist) ? 0 : t / dist });
            }
            hits.Sort((a, b) => a.m_Distance.CompareTo(b.m_Distance));
            return hits;
        }
        static bool RayBox(Vector2 o, Vector2 d, Aabb b, out float tHit, out Vector2 n)
        {
            float tmin = 0f, tmax = float.MaxValue; n = Vector2.zero; tHit = 0;
            for (int ax = 0; ax < 2; ax++)
            {
                float oo = ax == 0 ? o.x : o.y, dd = ax == 0 ? d.x : d.y, lo = ax == 0 ? b.x0 : b.y0, hi = ax == 0 ? b.x1 : b.y1;
                if (Mathf.Abs(dd) < 1e-9f) { if (oo < lo || oo > hi) return false; continue; }
                float t1 = (lo - oo) / dd, t2 = (hi - oo) / dd; float sgn = -1f;
                if (t1 > t2) { var s = t1; t1 = t2; t2 = s; sgn = 1f; }
                if (t1 > tmin) { tmin = t1; n = ax == 0 ? new Vector2(sgn, 0) : new Vector2(0, sgn); }
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }
            tHit = tmin;
            return true;
        }
        static void CastCheckEntry(Entry e, Collider2D c, Rigidbody2D rb, uint collMask, Vector2 ctr, Vector2 half, Vector2 direction, float distance, bool vertical, bool fastVertY, float invDirY, List<RaycastHit2D> hits)
        {
            if (e.c.m_Destroyed || ReferenceEquals(e.c, c) || (rb != null && ReferenceEquals(e.rb, rb)) || e.c.m_IsTrigger) return;
            if ((collMask & e.layerBit) == 0) return;
            float x0 = e.box.x0 - half.x, x1 = e.box.x1 + half.x;
            if (vertical)
            {
                if (ctr.x < x0 || ctr.x > x1) return;
                if (fastVertY && !float.IsNaN(e.box.y0) && !float.IsNaN(e.box.y1))
                {
                    float y0 = e.box.y0 - half.y, y1 = e.box.y1 + half.y;
                    float t; Vector2 norm;
                    if (direction.y > 0f)
                    {
                        if (ctr.y > y1) return;
                        if (ctr.y >= y0) { t = 0f; norm = Vector2.zero; }
                        else { t = (y0 - ctr.y) * invDirY; norm = new Vector2(0f, -1f); }
                    }
                    else
                    {
                        if (ctr.y < y0) return;
                        if (ctr.y <= y1) { t = 0f; norm = Vector2.zero; }
                        else { t = (y1 - ctr.y) * invDirY; norm = new Vector2(0f, 1f); }
                    }
                    if (t <= distance)
                        hits.Add(new RaycastHit2D { m_Collider = e.c, m_Point = new Vector2(ctr.x + direction.x * t, ctr.y + direction.y * t), m_Normal = norm, m_Distance = t });
                    return;
                }
            }
            var grown = new Aabb { x0 = x0, x1 = x1, y0 = e.box.y0 - half.y, y1 = e.box.y1 + half.y };
            float tHit; Vector2 hitNorm;
            if (RayBox(ctr, direction, grown, out tHit, out hitNorm) && tHit <= distance)
                hits.Add(new RaycastHit2D { m_Collider = e.c, m_Point = ctr + direction * tHit, m_Normal = hitNorm, m_Distance = tHit });
        }

        [ThreadStatic] static List<RaycastHit2D> castHits;
        static readonly Comparison<RaycastHit2D> s_CastComparison = (a, b) => a.m_Distance.CompareTo(b.m_Distance);
        public static int Cast(Collider2D c, Vector2 dir, RaycastHit2D[] results, float distance)
        {
            var me = AabbOf(c); var rb = c.attachedRigidbody;
            var ctr = new Vector2((me.x0 + me.x1) / 2, (me.y0 + me.y1) / 2); var half = new Vector2((me.x1 - me.x0) / 2, (me.y1 - me.y0) / 2);
            // Cast never dispatches callbacks. A per-thread scratch list retains the exact
            // framework sort/tie order while avoiding a list and backing array per enemy.
            var hits = castHits ?? (castHits = new List<RaycastHit2D>());
            hits.Clear();
            var direction = dir.normalized;
            bool vertical = Mathf.Abs(direction.x) < 1e-9f; // same test as RayBox's x slab
            bool fastVertY = vertical && Mathf.Abs(direction.y) >= 1e-9f && !float.IsNaN(ctr.y) && !float.IsNaN(half.y);
            float invDirY = fastVertY ? (1f / direction.y) : 0f;
            int layer = c.gameObject.m_Layer;
            uint collMask = CollisionMask(layer);
            EnsureGathered();
            var md = MaskDataFor(unchecked((int)collMask));
            if (vertical && entriesOrdered && !float.IsNaN(ctr.x) && !float.IsNaN(half.x))
            {
                var wide = md.wide;
                for (int i = 0; i < wide.Count; i++)
                    CastCheckEntry(wide[i], c, rb, collMask, ctr, half, direction, distance, true, fastVertY, invDirY, hits);
                var narrow = md.narrow;
                int nn = narrow.Count;
                float castMinX = ctr.x - half.x - (Mathf.Abs(ctr.x) + half.x) * 1e-6f - 1e-5f;
                int start = LowerBoundMaxX1(md.narrowPrefixMaxX1, nn, castMinX);
                for (int i = start; i < nn; i++)
                {
                    var e = narrow[i];
                    if (e.box.x0 - half.x > ctr.x) break;
                    CastCheckEntry(e, c, rb, collMask, ctr, half, direction, distance, true, fastVertY, invDirY, hits);
                }
            }
            else
            {
                var candidates = md.items;
                int n = candidates.Count;
                for (int i = 0; i < n; i++)
                {
                    var e = candidates[i];
                    if (vertical && entriesOrdered && e.box.x0 - half.x > ctr.x) break;
                    CastCheckEntry(e, c, rb, collMask, ctr, half, direction, distance, vertical, fastVertY, invDirY, hits);
                }
            }
            hits.Sort(s_CastComparison);
            int k = Mathf.Min(hits.Count, results.Length); for (int i = 0; i < k; i++) results[i] = hits[i];
            hits.Clear(); // do not retain despawned scene objects between casts
            return k;
        }
    }
}
