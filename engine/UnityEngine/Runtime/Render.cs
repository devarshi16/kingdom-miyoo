// KNL render system: collects visible renderers, sorts them Unity-style and draws them through
// the native core (knlcore) into a 320x240 framebuffer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEngine;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace KNL
{
    public static class Native
    {
        const string Lib = "knlcore";
        [DllImport(Lib)] public static extern int knl_init(int w, int h, int scale, int window);
        [DllImport(Lib)] public static extern int knl_has_window();
        [DllImport(Lib)] public static extern void knl_shutdown();
        [DllImport(Lib)] public static extern int knl_tex_load_png(string path, out int w, out int h);
        [DllImport(Lib)] public static extern int knl_tex_create(int w, int h, byte[] rgba);
        [DllImport(Lib)] public static extern void knl_clear(uint rgba);
        [DllImport(Lib)] public static extern void knl_draw(int tex, float a, float b, float c, float d, float tx, float ty, uint tint, int mode);
        [DllImport(Lib)] public static extern int knl_tex_from_pack_indexed(long off, int w, int h, int npal);
        [DllImport(Lib)] public static extern int knl_tex_from_pack_rgba(long off, int w, int h);
        [DllImport(Lib)] public static extern long knl_tex_bytes();
        [DllImport(Lib)] public static extern void knl_draw_quad(int tex, float x0, float y0, float x1, float y1, float x3, float y3, float u0, float v0, float u1, float v1, float u3, float v3, uint rgba, int flags, int cx0, int cy0, int cx1, int cy1);
        [DllImport(Lib)] public static extern void knl_draw_lit(int tex, float a, float b, float c, float d, float tx, float ty, uint tint, int[] mul12, int[] add3, uint recA, uint recB, int flags);
        [DllImport(Lib)] public static extern void knl_draw_lit_flat(int tex, float a, float b, float c, float d, float tx, float ty, uint tint, int mr, int mg, int mb, int ar, int ag, int ab, uint recA, uint recB, int flags);
        [DllImport(Lib)] public static extern void knl_quad_gradient(float x0, float y0, float x1, float y1, uint c00, uint c10, uint c01, uint c11, int mode);
        [DllImport(Lib)] public static extern void knl_stats(out int sprites, out int pixels);
        [DllImport(Lib)] public static extern void knl_reflect(int y0, int y1, float scale, uint tint, float t, float amp);
        [DllImport(Lib)] public static extern int knl_save_png(string path, int scale);
        [DllImport(Lib)] public static extern int knl_present();
        [DllImport(Lib)] public static extern float knl_raster_ms();
        [DllImport(Lib)] public static extern float knl_draw_ms();
        [DllImport(Lib)] public static extern float knl_flip_ms();
        [DllImport(Lib)] public static extern uint knl_buttons();
        [DllImport(Lib)] public static extern int knl_take_menu_tap();
        [DllImport(Lib)] public static extern uint knl_ticks_ms();
    }

    /// Per-sprite pixel data exported by convert.py (cut out of its atlas, mesh-masked).
    public sealed class SpriteData
    {
        public Rect rect; public Vector2 pivot; public float ppu = 32f;
        public string img; public int imgW, imgH, offX, offY;
        public Texture2D atlas;
        public string name;
        internal float centerX, centerY, halfX, halfY;
        void CacheBounds()
        {
            float inv = 1f / ppu;
            centerX = (offX + imgW * .5f - pivot.x * rect.width) * inv;
            centerY = (offY + imgH * .5f - pivot.y * rect.height) * inv;
            halfX = imgW * .5f * inv; halfY = imgH * .5f * inv;
        }
        int tex = -2;
        long packOff = -1; int packFmt, packPal;        // device pack: absolute offset of palette/pixels

        static Dictionary<string, SpriteData> index;
        public static SpriteData For(string file, long pid)
        {
            if (index == null) LoadIndex();
            SpriteData s;
            return index.TryGetValue(file + ":" + pid, out s) ? s : null;
        }
        static void LoadIndex()
        {
            index = new Dictionary<string, SpriteData>();
            if (Pack.Active) { LoadPackIndex(); return; }
            var list = (List<object>)Json.ParseFile(Path.Combine(Paths.DataDir, "sprites.json"));
            foreach (JObj e in list)
            {
                if (!e.ContainsKey("img")) continue;
                var r = (JObj)e["rect"]; var sz = (List<object>)e["img_size"]; var off = (List<object>)e["img_offset"];
                var s = new SpriteData
                {
                    rect = new Rect(Json.F(r, "x"), Json.F(r, "y"), Json.F(r, "width"), Json.F(r, "height")),
                    pivot = Json.V2(e["pivot"]), ppu = Json.F(e, "ppu", 32f), img = (string)e["img"],
                    imgW = (int)(double)sz[0], imgH = (int)(double)sz[1], offX = (int)(double)off[0], offY = (int)(double)off[1],
                };
                s.CacheBounds();
                index[(string)e["file"] + ":" + (long)(double)e["path_id"]] = s;
            }
        }
        // pack entry "sprites": records of file, pid, name, rect, pivot, ppu, size, offset, fmt, palette, pixels
        static void LoadPackIndex()
        {
            long baseOff; int len;
            if (!Pack.Locate("sprites", out baseOff, out len)) return;
            var b = Pack.Read("sprites");
            int p = 12, n = BitConverter.ToInt32(b, 8);
            Func<string> str = () => { int l = 0, sh = 0; byte x; do { x = b[p++]; l |= (x & 0x7F) << sh; sh += 7; } while ((x & 0x80) != 0); var r = System.Text.Encoding.UTF8.GetString(b, p, l); p += l; return r; };
            for (int i = 0; i < n; i++)
            {
                string file = str(); long pid = BitConverter.ToInt64(b, p); p += 8; string nm = str();
                var s = new SpriteData { name = nm };
                s.rect = new Rect(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8), BitConverter.ToSingle(b, p + 12));
                s.pivot = new Vector2(BitConverter.ToSingle(b, p + 16), BitConverter.ToSingle(b, p + 20)); s.ppu = BitConverter.ToSingle(b, p + 24);
                s.imgW = BitConverter.ToInt32(b, p + 28); s.imgH = BitConverter.ToInt32(b, p + 32); s.offX = BitConverter.ToInt32(b, p + 36); s.offY = BitConverter.ToInt32(b, p + 40);
                p += 44;
                s.packFmt = b[p]; s.packPal = BitConverter.ToUInt16(b, p + 1); p += 3;
                s.packOff = baseOff + p;
                p += s.packFmt == 0 ? s.packPal * 4 + s.imgW * s.imgH : s.imgW * s.imgH * 4;
                s.CacheBounds();
                index[file + ":" + pid] = s;
            }
        }
        public int Texture
        {
            get
            {
                if (tex == -2)
                {
                    int w, h;
                    if (packOff >= 0)
                        tex = packFmt == 0 ? Native.knl_tex_from_pack_indexed(packOff, imgW, imgH, packPal) : Native.knl_tex_from_pack_rgba(packOff, imgW, imgH);
                    else
                        tex = Native.knl_tex_load_png(Path.Combine(Paths.DataDir, img), out w, out h);
                }
                return tex;
            }
        }
    }

    public static class RenderSystem
    {
        public static int Width = 320, Height = 240;
        public static float OrthoSizeOverride = 3.75f;      // D2: 240 px / 32 ppu / 2
        public static Camera MainCamera;
        public static Vector3? CameraOverride;               // dev/debug: force camera position
        public static Color ClearColor = new Color(0.36f, 0.42f, 0.55f, 1f);
        public static int LastSprites, LastPixels, LastCandidates;

        struct Item { public SpriteRenderer sr; public MeshRenderer mr; public Matrix4x4 m; public float dist; public int order; public int id; }
        static readonly List<Item> items = new List<Item>();
        // sort keys kept apart from the 100-byte Items so the sort moves 16-byte structs (M5); the comparison
        // is a total order (id breaks ties), so the draw order is the same as sorting the Items themselves
        struct Key { public int order; public float dist; public int id, idx; }
        sealed class KeyOrder : IComparer<Key>
        {
            public int Compare(Key a, Key b)
            {
                if (a.order != b.order) return a.order.CompareTo(b.order);
                int d = b.dist.CompareTo(a.dist);
                return d != 0 ? d : a.id.CompareTo(b.id);
            }
        }
        static readonly KeyOrder keyOrder = new KeyOrder();
        static Key[] keys = new Key[256];

        public static void Init(bool window)
        {
            int rc = Native.knl_init(Width, Height, 2, window ? 1 : 0);
            if (rc != 0) throw new Exception("knl_init failed: " + rc);
        }

        /// Unity's Camera.main: first enabled camera on an active GameObject tagged "MainCamera".
        static Camera s_TaggedCache; static int s_TaggedFrame = -1;
        public static Camera TaggedMainCamera()
        {
            if (s_TaggedFrame == Time.frameCount && s_TaggedCache != null && !s_TaggedCache.m_Destroyed) return s_TaggedCache;
            s_TaggedCache = null;
            var cams = Camera.s_All;
            int count = cams.Count;
            for (int i = 0; i < count; i++)
            {
                var c = cams[i];
                if (c != null && !c.m_Destroyed && c.m_Enabled && c.m_GameObject != null && !c.m_GameObject.m_Destroyed && c.m_GameObject.m_Tag == "MainCamera" && c.m_GameObject.activeInHierarchy)
                { s_TaggedCache = c; break; }
            }
            s_TaggedFrame = Time.frameCount;
            return s_TaggedCache;
        }

        public static Camera FindMainCamera()
        {
            var cams = Camera.s_All;
            int count = cams.Count;
            for (int i = 0; i < count; i++)
            {
                var c = cams[i];
                if (c != null && !c.m_Destroyed && c.m_GameObject != null && !c.m_GameObject.m_Destroyed && c.m_GameObject.activeInHierarchy && c.m_GameObject.m_Tag == "MainCamera")
                    return c;
            }
            for (int i = 0; i < count; i++)
            {
                var c = cams[i];
                if (c != null && !c.m_Destroyed && c.m_GameObject != null && !c.m_GameObject.m_Destroyed && c.m_GameObject.activeInHierarchy && c.orthographic)
                    return c;
            }
            return null;
        }

        static Camera s_InterfaceCameraCache;
        static int s_InterfaceCameraFrame = -1;
        public static Camera InterfaceCamera
        {
            get
            {
                if (s_InterfaceCameraFrame == Time.frameCount) return s_InterfaceCameraCache;
                s_InterfaceCameraCache = null;
                var cams = Camera.s_All;
                int count = cams.Count;
                for (int i = 0; i < count; i++)
                {
                    var c = cams[i];
                    if (c != null && !c.m_Destroyed && c.m_Enabled && c.m_GameObject != null && !c.m_GameObject.m_Destroyed && c.m_GameObject.activeInHierarchy &&
                        (c.m_GameObject.m_Tag == "InterfaceCamera" || c.m_GameObject.name == "Interface Camera"))
                    {
                        s_InterfaceCameraCache = c;
                        break;
                    }
                }
                s_InterfaceCameraFrame = Time.frameCount;
                return s_InterfaceCameraCache;
            }
        }

        static Vector3 CamPos()
        {
            if (CameraOverride.HasValue) return CameraOverride.Value;
            return MainCamera != null ? MainCamera.transform.position : new Vector3(0, 0, -10);
        }

        static float PixelsPerUnit { get { return Height / (2f * OrthoSizeOverride); } }

        public static Vector3 WorldToScreen(Camera c, Vector3 p)
        {
            var cp = CamPos(); float k = PixelsPerUnit;
            return new Vector3((p.x - cp.x) * k + Width / 2f, (p.y - cp.y) * k + Height / 2f, p.z - cp.z);
        }
        public static Vector3 ScreenToWorld(Camera c, Vector3 s)
        {
            var cp = CamPos(); float k = PixelsPerUnit;
            return new Vector3((s.x - Width / 2f) / k + cp.x, (s.y - Height / 2f) / k + cp.y, s.z + cp.z);
        }

        public static Bounds BoundsOf(Renderer r)
        {
            var sr = r as SpriteRenderer;
            if (sr == null)
            {
                // Fire.ReflectedLight derives the reflection axis from Water.renderer.bounds.max.y.
                // A zero-size point at the water object's centre gives that pass the wrong axis.
                // Transform every vertex: the water quad has a negative Y scale, and using only
                // its local min/max would also fail for rotated or mirrored meshes.
                var mf = r is MeshRenderer ? r.gameObject.GetComponent<MeshFilter>() : null;
                var mesh = mf != null ? mf.m_Mesh : null;
                if (mesh == null || mesh.m_Vertices.Length == 0) return new Bounds(r.transform.position, Vector3.zero);
                var matrix = r.transform.localToWorldMatrix;
                var bounds = new Bounds(matrix.MultiplyPoint3x4(mesh.m_Vertices[0]), Vector3.zero);
                for (int i = 1; i < mesh.m_Vertices.Length; i++) bounds.Encapsulate(matrix.MultiplyPoint3x4(mesh.m_Vertices[i]));
                return bounds;
            }
            if (sr.m_Sprite == null) return new Bounds(r.transform.position, Vector3.zero);
            var b = sr.m_Sprite.bounds; var m = r.transform.localToWorldMatrix;
            var res = new Bounds(m.MultiplyPoint3x4(b.min), Vector3.zero);
            res.Encapsulate(m.MultiplyPoint3x4(b.max));
            res.Encapsulate(m.MultiplyPoint3x4(new Vector3(b.min.x, b.max.y, 0)));
            res.Encapsulate(m.MultiplyPoint3x4(new Vector3(b.max.x, b.min.y, 0)));
            return res;
        }

        static readonly List<Item> s_UiItems = new List<Item>();
        static Key[] s_UiKeys = new Key[64];
        static readonly List<Item> s_ReflectionItems = new List<Item>();
        static Key[] s_ReflectionKeys = new Key[16];

        public static bool CameraIncludesLayer(Camera camera, int layer)
        {
            return camera == null || (uint)layer < 32 && (camera.cullingMask & (1 << layer)) != 0;
        }

        internal static void PrepareSpriteBounds(SpriteRenderer sr, Transform tr, SpriteData data)
        {
            tr.UpdateWorld();
            if (sr.m_RenderBoundsStamp == tr.m_Stamp && ReferenceEquals(sr.m_RenderBoundsData, data)
                && sr.m_RenderBoundsFlipX == sr.m_FlipX && sr.m_RenderBoundsFlipY == sr.m_FlipY) return;
            var m = tr.localToWorldMatrix;
            float lx = sr.m_FlipX ? -data.centerX : data.centerX, ly = sr.m_FlipY ? -data.centerY : data.centerY;
            sr.m_RenderOriginX = m.m03; sr.m_RenderOriginY = m.m13;
            sr.m_RenderCenterX = m.m00 * lx + m.m01 * ly + m.m03;
            sr.m_RenderCenterY = m.m10 * lx + m.m11 * ly + m.m13;
            sr.m_RenderHalfX = Mathf.Abs(m.m00) * data.halfX + Mathf.Abs(m.m01) * data.halfY;
            sr.m_RenderHalfY = Mathf.Abs(m.m10) * data.halfX + Mathf.Abs(m.m11) * data.halfY;
            sr.m_RenderBoundsData = data; sr.m_RenderBoundsStamp = tr.m_Stamp;
            sr.m_RenderBoundsFlipX = sr.m_FlipX; sr.m_RenderBoundsFlipY = sr.m_FlipY;
        }

        static int s_RenderersVersion = 1, s_BuiltRenderersVersion = -1;
        static int s_BuiltMainMask = int.MinValue, s_BuiltIcMask = int.MinValue, s_BuiltReflMask = int.MinValue;
        static int s_NewSinceBucket;
        static bool s_BuiltLite, s_MeshesDirty = true, s_ReflectDirty = true;
        const float ChunkInvSize = 0.25f; // 4 world units per horizontal chunk
        static readonly Dictionary<int, List<SpriteRenderer>> s_StaticChunks = new Dictionary<int, List<SpriteRenderer>>();
        static readonly List<SpriteRenderer> s_StaticChunkedList = new List<SpriteRenderer>();
        static readonly List<SpriteRenderer> s_DynamicSprites = new List<SpriteRenderer>();
        static readonly List<SpriteRenderer> s_UiSprites = new List<SpriteRenderer>();
        static readonly List<SpriteRenderer> s_ReflectSprites = new List<SpriteRenderer>();
        static readonly List<MeshRenderer> s_ActiveMeshes = new List<MeshRenderer>();
        static int s_VisitPass;

        public static void MarkRenderersDirty() { unchecked { s_RenderersVersion++; } s_MeshesDirty = true; s_ReflectDirty = true; }

        internal static void OnRendererChanged(Renderer r)
        {
            if (r == null || r.m_Destroyed) return;
            if (s_BuiltRenderersVersion == -1) return;
            var sr = r as SpriteRenderer;
            if (sr != null)
            {
                if (!sr.m_InStaticChunk && !sr.m_InDynamicList)
                {
                    sr.m_InDynamicList = true;
                    s_DynamicSprites.Add(sr);
                    s_NewSinceBucket++;
                }
                if (!s_BuiltLite) s_ReflectDirty = true;
                return;
            }
            if (r is MeshRenderer) s_MeshesDirty = true;
        }

        internal static void OnLayerChanged(GameObject go)
        {
            if (go == null || s_BuiltRenderersVersion == -1) return;
            var comps = go.m_Components;
            int n = comps.Count;
            for (int i = 0; i < n; i++)
            {
                var r = comps[i] as Renderer;
                if (r == null) continue;
                var sr = r as SpriteRenderer;
                if (sr != null)
                {
                    if (sr.m_InStaticChunk) DemoteSprite(sr);
                    else if (!sr.m_InDynamicList) { sr.m_InDynamicList = true; s_DynamicSprites.Add(sr); }
                    if (!s_BuiltLite) s_ReflectDirty = true;
                }
                else if (r is MeshRenderer) s_MeshesDirty = true;
            }
        }

        internal static void DemoteSprite(SpriteRenderer sr)
        {
            if (sr == null || !sr.m_InStaticChunk) return;
            sr.m_InStaticChunk = false;
            if (!sr.m_InDynamicList)
            {
                sr.m_InDynamicList = true;
                s_DynamicSprites.Add(sr);
            }
        }

        internal static void OnTransformDirty(GameObject go)
        {
            if (go == null) return;
            var comps = go.m_Components;
            for (int i = 0; i < comps.Count; i++)
            {
                var sr = comps[i] as SpriteRenderer;
                if (sr != null && sr.m_InStaticChunk) DemoteSprite(sr);
            }
        }

        static int ChunkOf(float x) { return (int)Mathf.Floor(x * ChunkInvSize); }

        static void RebuildBuckets(Camera mainCam, Camera ic, bool hasIc, Camera reflectionCamera, bool lite)
        {
            for (int i = 0; i < s_StaticChunkedList.Count; i++)
            {
                var old = s_StaticChunkedList[i];
                old.m_InStaticChunk = false;
                if (old.m_GameObject != null && old.m_GameObject.m_Transform != null)
                    old.m_GameObject.m_Transform.m_HasChunkedRenderer = false;
            }
            s_StaticChunkedList.Clear();
            for (int i = 0; i < s_DynamicSprites.Count; i++) s_DynamicSprites[i].m_InDynamicList = false;
            foreach (var kv in s_StaticChunks) kv.Value.Clear();
            s_DynamicSprites.Clear();
            s_UiSprites.Clear();
            s_ReflectSprites.Clear();
            s_ActiveMeshes.Clear();

            var all = Renderer.s_All;
            int count = all.Count;
            for (int i = 0; i < count; i++)
            {
                var r = all[i];
                if (r == null || r.m_Destroyed) continue;
                var g = r.m_GameObject;
                if (g == null || g.m_Destroyed) continue;
                if (!r.m_RendererEnabled || !g.activeInHierarchy) continue;
                bool mainLayer = CameraIncludesLayer(mainCam, g.m_Layer);
                bool interfaceLayer = hasIc && CameraIncludesLayer(ic, g.m_Layer);
                if (!mainLayer && !interfaceLayer)
                {
                    var reflected = r as SpriteRenderer;
                    if (!lite && reflectionCamera != null && CameraIncludesLayer(reflectionCamera, g.m_Layer) && reflected != null)
                        s_ReflectSprites.Add(reflected);
                    continue;
                }
                var sr = r as SpriteRenderer;
                if (sr != null)
                {
                    if (interfaceLayer && !mainLayer) { s_UiSprites.Add(sr); continue; }
                    var sd = sr.m_Sprite != null ? sr.m_Sprite.data : null;
                    if (sd == null) { sr.m_InDynamicList = true; s_DynamicSprites.Add(sr); continue; }
                    var tr = g.m_Transform;
                    PrepareSpriteBounds(sr, tr, sd);
                    int c0 = ChunkOf(sr.m_RenderCenterX - sr.m_RenderHalfX);
                    int c1 = ChunkOf(sr.m_RenderCenterX + sr.m_RenderHalfX);
                    if (c1 - c0 <= 3)
                    {
                        sr.m_InStaticChunk = true;
                        tr.m_HasChunkedRenderer = true;
                        s_StaticChunkedList.Add(sr);
                        for (int ch = c0; ch <= c1; ch++)
                        {
                            List<SpriteRenderer> bucket;
                            if (!s_StaticChunks.TryGetValue(ch, out bucket)) s_StaticChunks[ch] = bucket = new List<SpriteRenderer>();
                            bucket.Add(sr);
                        }
                    }
                    else
                    {
                        sr.m_InDynamicList = true;
                        s_DynamicSprites.Add(sr);
                    }
                    continue;
                }
                var mr = r as MeshRenderer;
                if (mr != null && mainLayer) s_ActiveMeshes.Add(mr);
            }
            s_BuiltRenderersVersion = s_RenderersVersion;
            s_BuiltMainMask = mainCam != null ? mainCam.cullingMask : -1;
            s_BuiltIcMask = hasIc ? ic.cullingMask : 0;
            s_BuiltReflMask = reflectionCamera != null ? reflectionCamera.cullingMask : 0;
            s_BuiltLite = lite;
            s_MeshesDirty = false;
            s_ReflectDirty = false;
            s_NewSinceBucket = 0;
        }

        static void RebuildMeshes(Camera mainCam)
        {
            s_ActiveMeshes.Clear();
            var all = Renderer.s_All;
            int count = all.Count;
            for (int i = 0; i < count; i++)
            {
                var mr = all[i] as MeshRenderer;
                if (mr == null || mr.m_Destroyed || !mr.m_RendererEnabled) continue;
                var g = mr.m_GameObject;
                if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                if (CameraIncludesLayer(mainCam, g.m_Layer)) s_ActiveMeshes.Add(mr);
            }
            s_MeshesDirty = false;
        }

        static void RebuildReflections(Camera mainCam, Camera ic, bool hasIc, Camera reflectionCamera)
        {
            s_ReflectSprites.Clear();
            if (reflectionCamera != null)
            {
                var all = Renderer.s_All;
                int count = all.Count;
                for (int i = 0; i < count; i++)
                {
                    var sr = all[i] as SpriteRenderer;
                    if (sr == null || sr.m_Destroyed || !sr.m_RendererEnabled) continue;
                    var g = sr.m_GameObject;
                    if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                    if (CameraIncludesLayer(mainCam, g.m_Layer)) continue;
                    if (hasIc && CameraIncludesLayer(ic, g.m_Layer)) continue;
                    if (CameraIncludesLayer(reflectionCamera, g.m_Layer)) s_ReflectSprites.Add(sr);
                }
            }
            s_ReflectDirty = false;
        }

        static void CollectMainSprite(SpriteRenderer sr, Vector3 cp, float halfW, float halfH, float viewHalfW, float viewHalfH, Camera ic, bool hasIc, Vector3 icPos, float icHalfW, float icHalfH)
        {
            if (sr.m_Destroyed || !sr.m_RendererEnabled || sr.m_Sprite == null || sr.m_Sprite.data == null) return;
            var g = sr.m_GameObject;
            if (g == null || g.m_Destroyed || !g.activeInHierarchy) return;
            LastCandidates++;
            var tr = g.m_Transform;
            var sd = sr.m_Sprite.data;
            PrepareSpriteBounds(sr, tr, sd);
            float wx = sr.m_RenderOriginX, wy = sr.m_RenderOriginY;
            bool mainLayer = CameraIncludesLayer(MainCamera, g.m_Layer);
            bool mainView = mainLayer && Mathf.Abs(wx - cp.x) <= halfW + 8f && Mathf.Abs(wy - cp.y) <= halfH + 8f;
            bool uiView = !mainView && hasIc && CameraIncludesLayer(ic, g.m_Layer) && Mathf.Abs(wx - icPos.x) <= icHalfW && Mathf.Abs(wy - icPos.y) <= icHalfH;
            if (!mainView && !uiView) return;
            var view = mainView ? cp : icPos;
            if (Mathf.Abs(sr.m_RenderCenterX - view.x) > viewHalfW + sr.m_RenderHalfX
                || Mathf.Abs(sr.m_RenderCenterY - view.y) > viewHalfH + sr.m_RenderHalfY) return;
            var m = tr.localToWorldMatrix;
            if (mainView)
                items.Add(new Item { sr = sr, m = m, dist = m.m23 - cp.z, order = sr.m_SortingOrder, id = sr.m_InstanceID });
            else
                s_UiItems.Add(new Item { sr = sr, m = m, dist = m.m23 - icPos.z, order = sr.m_SortingOrder, id = sr.m_InstanceID });
        }

        public static void RenderFrame()
        {
            long pt = Prof.Now();
            UIRender.Prepare();
            pt = Prof.Add("render: UI layout", pt);
            var cp = CamPos();
            float k = PixelsPerUnit;
            float viewHalfW = Width / (2f * k) + 1f / k, viewHalfH = Height / (2f * k) + 1f / k;
            float halfW = Width / 2f / k + 4f, halfH = Height / 2f / k + 4f;   // generous cull margin (world units)
            Native.knl_clear(MainCamera != null && !CameraOverride.HasValue ? MainCamera.m_BackgroundColor.ToRGBA32() | 0xFF000000u : ClearColor.ToRGBA32());

            var ic = InterfaceCamera;
            bool hasIc = ic != null && ic.m_Enabled && ic.m_GameObject != null && ic.m_GameObject.activeInHierarchy;
            Vector3 icPos = hasIc ? ic.transform.position : Vector3.zero;
            float icHalfW = Width / 2f / k + 2f, icHalfH = Height / 2f / k + 2f;
            if (hasIc) s_UiItems.Clear();
            s_ReflectionItems.Clear();
            Camera reflectionCamera = null;
            bool lite = VisualQuality.Lite;
            if (!lite)
            {
                var cams = Camera.s_All;
                for (int i = 0; i < cams.Count; i++)
                {
                    var camera = cams[i];
                    if (camera != null && !camera.m_Destroyed && camera.m_GameObject != null && camera.gameObject.activeInHierarchy
                        && camera.gameObject.name == "Reflection Camera") { reflectionCamera = camera; break; }
                }
            }

            int mainMask = MainCamera != null ? MainCamera.cullingMask : -1;
            int icMask = hasIc ? ic.cullingMask : 0;
            int reflMask = reflectionCamera != null ? reflectionCamera.cullingMask : 0;
            // Re-bucket only on explicit dirty, camera/mode change, or after bulk level generation (>256 brand-new sprites).
            if (s_BuiltRenderersVersion != s_RenderersVersion
                || s_BuiltMainMask != mainMask || s_BuiltIcMask != icMask || s_BuiltReflMask != reflMask || s_BuiltLite != lite
                || s_NewSinceBucket >= 256)
                RebuildBuckets(MainCamera, ic, hasIc, reflectionCamera, lite);
            else
            {
                if (s_MeshesDirty) RebuildMeshes(MainCamera);
                if (!lite && s_ReflectDirty) RebuildReflections(MainCamera, ic, hasIc, reflectionCamera);
            }

            items.Clear();
            LastCandidates = 0;
            int visit = ++s_VisitPass;
            int c0 = ChunkOf(cp.x - viewHalfW);
            int c1 = ChunkOf(cp.x + viewHalfW);
            for (int ch = c0; ch <= c1; ch++)
            {
                List<SpriteRenderer> bucket;
                if (!s_StaticChunks.TryGetValue(ch, out bucket)) continue;
                int bcount = bucket.Count;
                for (int i = 0; i < bcount; i++)
                {
                    var sr = bucket[i];
                    if (!sr.m_InStaticChunk || sr.m_VisitStamp == visit || sr.m_Destroyed || !sr.m_RendererEnabled) continue;
                    var g = sr.m_GameObject;
                    if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                    sr.m_VisitStamp = visit;
                    LastCandidates++;
                    // Static chunked sprites have verified cached bounds and valid world matrix.
                    if (Mathf.Abs(sr.m_RenderOriginX - cp.x) > halfW + 8f || Mathf.Abs(sr.m_RenderOriginY - cp.y) > halfH + 8f) continue;
                    if (Mathf.Abs(sr.m_RenderCenterX - cp.x) > viewHalfW + sr.m_RenderHalfX
                        || Mathf.Abs(sr.m_RenderCenterY - cp.y) > viewHalfH + sr.m_RenderHalfY) continue;
                    var m = g.m_Transform.localToWorldMatrix;
                    items.Add(new Item { sr = sr, m = m, dist = m.m23 - cp.z, order = sr.m_SortingOrder, id = sr.m_InstanceID });
                }
            }
            if (hasIc)
            {
                int ic0 = ChunkOf(icPos.x - viewHalfW);
                int ic1 = ChunkOf(icPos.x + viewHalfW);
                int uiVisit = ++s_VisitPass;
                for (int ch = ic0; ch <= ic1; ch++)
                {
                    List<SpriteRenderer> bucket;
                    if (!s_StaticChunks.TryGetValue(ch, out bucket)) continue;
                    int bcount = bucket.Count;
                    for (int i = 0; i < bcount; i++)
                    {
                        var sr = bucket[i];
                        if (!sr.m_InStaticChunk || sr.m_VisitStamp == uiVisit || sr.m_Destroyed || !sr.m_RendererEnabled) continue;
                        var g = sr.m_GameObject;
                        if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                        if (!CameraIncludesLayer(ic, g.m_Layer)) continue;
                        sr.m_VisitStamp = uiVisit;
                        if (Mathf.Abs(sr.m_RenderOriginX - cp.x) <= halfW + 8f && Mathf.Abs(sr.m_RenderOriginY - cp.y) <= halfH + 8f) continue;
                        if (Mathf.Abs(sr.m_RenderOriginX - icPos.x) > icHalfW || Mathf.Abs(sr.m_RenderOriginY - icPos.y) > icHalfH) continue;
                        if (Mathf.Abs(sr.m_RenderCenterX - icPos.x) > viewHalfW + sr.m_RenderHalfX
                            || Mathf.Abs(sr.m_RenderCenterY - icPos.y) > viewHalfH + sr.m_RenderHalfY) continue;
                        var m = g.m_Transform.localToWorldMatrix;
                        s_UiItems.Add(new Item { sr = sr, m = m, dist = m.m23 - icPos.z, order = sr.m_SortingOrder, id = sr.m_InstanceID });
                    }
                }
            }
            int dcount = s_DynamicSprites.Count;
            for (int i = 0; i < dcount; i++)
                CollectMainSprite(s_DynamicSprites[i], cp, halfW, halfH, viewHalfW, viewHalfH, ic, hasIc, icPos, icHalfW, icHalfH);

            if (hasIc)
            {
                int ucount = s_UiSprites.Count;
                for (int i = 0; i < ucount; i++)
                {
                    var sr = s_UiSprites[i];
                    if (sr.m_Destroyed || !sr.m_RendererEnabled || sr.m_Sprite == null || sr.m_Sprite.data == null) continue;
                    var g = sr.m_GameObject;
                    if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                    LastCandidates++;
                    var tr = g.m_Transform;
                    PrepareSpriteBounds(sr, tr, sr.m_Sprite.data);
                    if (Mathf.Abs(sr.m_RenderOriginX - icPos.x) > icHalfW || Mathf.Abs(sr.m_RenderOriginY - icPos.y) > icHalfH) continue;
                    if (Mathf.Abs(sr.m_RenderCenterX - icPos.x) > viewHalfW + sr.m_RenderHalfX
                        || Mathf.Abs(sr.m_RenderCenterY - icPos.y) > viewHalfH + sr.m_RenderHalfY) continue;
                    var m = tr.localToWorldMatrix;
                    s_UiItems.Add(new Item { sr = sr, m = m, dist = m.m23 - icPos.z, order = sr.m_SortingOrder, id = sr.m_InstanceID });
                }
            }
            if (!lite && reflectionCamera != null)
            {
                int rcount = s_ReflectSprites.Count;
                for (int i = 0; i < rcount; i++)
                {
                    var reflected = s_ReflectSprites[i];
                    if (reflected.m_Destroyed || !reflected.m_RendererEnabled || reflected.m_Sprite == null || reflected.m_Sprite.data == null) continue;
                    var matrix = reflected.m_GameObject.m_Transform.localToWorldMatrix;
                    s_ReflectionItems.Add(new Item { sr = reflected, m = matrix, dist = matrix.m23 - cp.z, order = reflected.m_SortingOrder, id = reflected.m_InstanceID });
                }
            }
            int mcount = s_ActiveMeshes.Count;
            for (int i = 0; i < mcount; i++)
            {
                var mr = s_ActiveMeshes[i];
                if (mr.m_Destroyed || !mr.m_RendererEnabled) continue;
                var mm = mr.m_GameObject.m_Transform.localToWorldMatrix;
                items.Add(new Item { mr = mr, m = mm, dist = mm.m23 - cp.z, order = mr.m_SortingOrder, id = mr.m_InstanceID });
            }
            pt = Prof.Add("render: collect + cull", pt);
            // Unity transparent queue: sorting layer (single 'Default' here), order in layer, then
            // back-to-front by distance along the camera axis.
            int n = items.Count;
            if (keys.Length < n) keys = new Key[n * 2];
            for (int i = 0; i < n; i++) { var it = items[i]; keys[i] = new Key { order = it.order, dist = it.dist, id = it.id, idx = i }; }
            Array.Sort(keys, 0, n, keyOrder);
            int rn = s_ReflectionItems.Count;
            if (s_ReflectionKeys.Length < rn) s_ReflectionKeys = new Key[rn * 2];
            for (int i = 0; i < rn; i++) { var it = s_ReflectionItems[i]; s_ReflectionKeys[i] = new Key { order = it.order, dist = it.dist, id = it.id, idx = i }; }
            Array.Sort(s_ReflectionKeys, 0, rn, keyOrder);
            PrepareLights(cp, halfW);
            pt = Prof.Add("render: sort", pt);
            for (int i = 0; i < n; i++)
            {
                var it = items[keys[i].idx];
                if (it.mr != null) { DrawMesh(it.mr, it.m, cp, k); pt = Prof.Add("render: meshes", pt); }
                else { DrawSprite(it.sr, it.m, cp, k); pt = Prof.Add("render: sprites", pt); }
            }
            LiteWeather.Draw();
            pt = Prof.Add("render: weather", pt);
            if (hasIc && s_UiItems.Count > 0)
            {
                int uin = s_UiItems.Count;
                if (s_UiKeys.Length < uin) s_UiKeys = new Key[uin * 2];
                for (int i = 0; i < uin; i++) { var it = s_UiItems[i]; s_UiKeys[i] = new Key { order = it.order, dist = it.dist, id = it.id, idx = i }; }
                Array.Sort(s_UiKeys, 0, uin, keyOrder);
                for (int i = 0; i < uin; i++)
                {
                    var it = s_UiItems[s_UiKeys[i].idx];
                    DrawSprite(it.sr, it.m, icPos, k);
                }
                pt = Prof.Add("render: interface", pt);
            }
            UIRender.Draw(cp, k);
            pt = Prof.Add("render: UI draw", pt);
            Native.knl_stats(out LastSprites, out LastPixels);
            EdgeIndicators.Draw(cp, k);
            CoinCounter.Draw();
        }

        static void DrawSprite(SpriteRenderer sr, Matrix4x4 m, Vector3 cp, float k)
        {
            var sd = sr.m_Sprite.data;
            // local sprite space (units) of texel (u, v), v counted from the image top:
            //   x = (offX + u - pivot.x*rect.w) / ppu ,  y = (offY + imgH - v - pivot.y*rect.h) / ppu
            float px = sd.pivot.x * sd.rect.width, py = sd.pivot.y * sd.rect.height;
            float sx = sr.m_FlipX ? -1f : 1f, sy = sr.m_FlipY ? -1f : 1f;
            float inv = 1f / sd.ppu;
            // Inline 2D transform of texel origin and basis vectors (avoids 3 Vector3s + 3 Matrix4x4 multiplies)
            float ox = sx * (sd.offX - px) * inv, oy = sy * (sd.offY + sd.imgH - py) * inv;
            float wox = m.m00 * ox + m.m01 * oy + m.m03;
            float woy = m.m10 * ox + m.m11 * oy + m.m13;
            float dux = sx * inv, dvy = -sy * inv;
            float tx = (wox - cp.x) * k + Width * 0.5f, ty = Height * 0.5f - (woy - cp.y) * k;
            float a = m.m00 * dux * k, b = -m.m10 * dux * k, c = m.m01 * dvy * k, d = -m.m11 * dvy * k;
            // Reject the actual transformed image before texture loading, material/light work and
            // P/Invoke. The broad collection margin intentionally includes many off-screen trees.
            float ax = a * sd.imgW, cy = c * sd.imgH, by = b * sd.imgW, dy = d * sd.imgH;
            float minX = tx + (ax < 0f ? ax : 0f) + (cy < 0f ? cy : 0f), maxX = tx + (ax > 0f ? ax : 0f) + (cy > 0f ? cy : 0f);
            float minY = ty + (by < 0f ? by : 0f) + (dy < 0f ? dy : 0f), maxY = ty + (by > 0f ? by : 0f) + (dy > 0f ? dy : 0f);
            if (maxX <= 0 || minX >= Width || maxY <= 0 || minY >= Height) return;
            int tex = sd.Texture;
            if (tex < 0) return;
            uint tint = sr.m_Color.ToRGBA32();
            var mat = sr.m_Materials.Length > 0 ? sr.m_Materials[0] : null;
            var si = ShadeInfo.Of(mat);
            if (!si.power)
            {
                int mode = si.additive ? 1 : 0;
                long tb = Prof.Level > 1 ? Prof.Now() : 0;
                Native.knl_draw(tex, a, b, c, d, tx, ty, tint, mode);
                if (Prof.Level > 1) Prof.Add("  sprite blit (C)", tb);
                return;
            }
            // Custom/PowerSprite2, evaluated once per sprite (D16):
            //   out = col * (1 - ov.a) * lerp(1, ambient + fakeLights, R) + ov.rgb * ov.a
            Color ov = si.overlay, ra = si.recolorA, rb = si.recolorB; float resp = si.response;
            var pb = sr.m_PropertyBlock;
            if (pb != null)
            {
                if (pb.hasOverlay) ov = pb.overlay;
                if (pb.hasRecolorA) ra = pb.recolorA;
                if (pb.hasRecolorB) rb = pb.recolorB;
                if (pb.hasAmbientResponse) resp = pb.ambientResponse;
            }
            int ar = (int)(ov.r * ov.a * 255f), ag = (int)(ov.g * ov.a * 255f), ab = (int)(ov.b * ov.a * 255f);
            if (ar < 0) ar = 0; else if (ar > 255) ar = 255;
            if (ag < 0) ag = 0; else if (ag > 255) ag = 255;
            if (ab < 0) ab = 0; else if (ab > 255) ab = 255;
            int flags = (si.recolor ? 1 : 0) | (si.additive ? 2 : 0);
            // Full mode interpolates four vertex samples, as does Lite for wide ground strips, where
            // one sample per sprite shows hard-edged blocks of torch light. Lite otherwise samples
            // the trimmed image center once, retaining ambient/night lighting and hit overlays while allowing flat palette
            // shading in the native blitter. Geometry, alpha and recoloring remain unchanged.
            float keep = 1f - ov.a;
            bool strip = sd.imgW >= 128 && sd.imgH <= 64;
            if (s_ActiveLightCount == 0 || resp == 0f || VisualQuality.Lite && !strip)
            {
                var amb = RenderSettings.s_AmbientSky;
                if (s_ActiveLightCount > 0 && resp != 0f && VisualQuality.Lite)
                {
                    float lx = sx * (sd.offX + sd.imgW * .5f - px) * inv;
                    float ly = sy * (sd.offY + sd.imgH * .5f - py) * inv;
                    amb = VertexLight(new Vector3(m.m00 * lx + m.m01 * ly + m.m03, m.m10 * lx + m.m11 * ly + m.m13, m.m20 * lx + m.m21 * ly + m.m23));
                }
                int m0 = (int)(keep * (1f + resp * (amb.r - 1f)) * 256f); if (m0 < 0) m0 = 0;
                int m1 = (int)(keep * (1f + resp * (amb.g - 1f)) * 256f); if (m1 < 0) m1 = 0;
                int m2 = (int)(keep * (1f + resp * (amb.b - 1f)) * 256f); if (m2 < 0) m2 = 0;
                mul12[0] = mul12[3] = mul12[6] = mul12[9] = m0;
                mul12[1] = mul12[4] = mul12[7] = mul12[10] = m1;
                mul12[2] = mul12[5] = mul12[8] = mul12[11] = m2;
                add3[0] = ar; add3[1] = ag; add3[2] = ab;
                long tl = Prof.Level > 1 ? Prof.Now() : 0;
                Native.knl_draw_lit_flat(tex, a, b, c, d, tx, ty, tint, m0, m1, m2, ar, ag, ab, ra.ToRGBA32(), rb.ToRGBA32(), flags);
                if (Prof.Level > 1) Prof.Add("  sprite blit lit (C)", tl);
                return;
            }
            // Strips take corner samples per 32 px column: a torch between the two ends of a
            // 4-unit ground tile would otherwise barely light it.
            int columns = strip && b == 0f && c == 0f ? sd.imgW / 32 : 1;
            for (int column = 0; column < columns; column++)
            {
            for (int corner = 0; corner < 4; corner++)
            {
                float cu = sd.imgW * (column + (corner & 1)) / (float)columns, cv = (corner & 2) != 0 ? sd.imgH : 0;
                var wp = m.MultiplyPoint3x4(new Vector3(sx * (sd.offX + cu - px) * inv, sy * (sd.offY + sd.imgH - cv - py) * inv, 0));
                Color vl = VertexLight(wp);
                mul12[corner * 3] = Mathf.Max(0, (int)(keep * (1f + resp * (vl.r - 1f)) * 256f));
                mul12[corner * 3 + 1] = Mathf.Max(0, (int)(keep * (1f + resp * (vl.g - 1f)) * 256f));
                mul12[corner * 3 + 2] = Mathf.Max(0, (int)(keep * (1f + resp * (vl.b - 1f)) * 256f));
            }
            add3[0] = ar; add3[1] = ag; add3[2] = ab;
            long tl2 = Prof.Level > 1 ? Prof.Now() : 0;
            Native.knl_draw_lit(tex, a, b, c, d, tx, ty, tint, mul12, add3, ra.ToRGBA32(), rb.ToRGBA32(),
                columns > 1 ? flags | column << 8 | columns << 16 : flags);
            if (Prof.Level > 1) Prof.Add("  sprite blit lit (C)", tl2);
            }
        }
        static readonly int[] mul12 = new int[12], add3 = new int[3];

        struct ActiveLight { public float x, y, z, w; }
        static readonly ActiveLight[] s_ActiveLights = new ActiveLight[64];
        static int s_ActiveLightCount;

        static void PrepareLights(Vector3 cp, float halfW)
        {
            s_ActiveLightCount = 0;
            Vector4[] lights;
            if (!Shader.s_VectorArrays.TryGetValue("_Light_PositionArray", out lights) || lights == null) return;
            float minX = cp.x - halfW - 4f, maxX = cp.x + halfW + 4f;
            for (int i = 0; i < lights.Length; i++)
            {
                float w = lights[i].w;
                if (w <= 0f) continue;
                float lx = lights[i].x;
                if (lx < minX || lx > maxX) continue;
                if (s_ActiveLightCount < s_ActiveLights.Length)
                    s_ActiveLights[s_ActiveLightCount++] = new ActiveLight { x = lx, y = lights[i].y, z = lights[i].z, w = w };
            }
        }

        /// ShadeSH9 with flat ambient (= RenderSettings.ambientSkyColor in gamma space) plus the
        /// LightFaker point lights: (1 - min(d / 3, 1)) * intensity * (0.49, 0.425, 0.34).
        static Color VertexLight(Vector3 p)
        {
            var amb = RenderSettings.s_AmbientSky;
            float r = amb.r, g = amb.g, b = amb.b;
            int n = s_ActiveLightCount;
            for (int i = 0; i < n; i++)
            {
                float dx = p.x - s_ActiveLights[i].x, dy = p.y - s_ActiveLights[i].y, dz = p.z - s_ActiveLights[i].z;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= 9f) continue;
                float f = (1f - Mathf.Sqrt(d2) * (1f / 3f)) * s_ActiveLights[i].w;
                r += f * 0.49f; g += f * 0.425f; b += f * 0.34f;
            }
            if (r < 0f) r = 0f;
            if (g < 0f) g = 0f;
            if (b < 0f) b = 0f;
            return new Color(r, g, b, 1f);
        }

        /// Gradient quads (sky / fill / haze: vertex colours written by the game's HorizontalGradient)
        /// and the water reflection pass. Other mesh effects (PostFX, motion blur) are skipped for now.
        static void DrawMesh(MeshRenderer mr, Matrix4x4 m, Vector3 cp, float k)
        {
            var mf = mr.gameObject.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.m_Mesh : null;
            var mat = mr.material;
            string shader = mat != null && mat.m_Shader != null ? mat.m_Shader.name : "";
            if (mesh == null || mesh.m_Vertices.Length < 4) return;
            if (shader.IndexOf("PostFX", StringComparison.Ordinal) >= 0) return;
            // corners in screen space
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            var scr = new Vector2[4];
            for (int i = 0; i < 4; i++)
            {
                var w = m.MultiplyPoint3x4(mesh.m_Vertices[i]);
                scr[i] = new Vector2((w.x - cp.x) * k + Width / 2f, Height / 2f - (w.y - cp.y) * k);
                x0 = Mathf.Min(x0, scr[i].x); x1 = Mathf.Max(x1, scr[i].x); y0 = Mathf.Min(y0, scr[i].y); y1 = Mathf.Max(y1, scr[i].y);
            }
            if (shader.IndexOf("Water", StringComparison.Ordinal) >= 0)
            {
                if (VisualQuality.Lite)
                {
                    Color top, bottom;
                    VisualQuality.WaterColors(mat.GetColor("_Color"), RenderSettings.s_AmbientSky, out top, out bottom);
                    Native.knl_quad_gradient(0, Mathf.Max(0, Mathf.Round(y0)), Width, Height, top.ToRGBA32(), top.ToRGBA32(), bottom.ToRGBA32(), bottom.ToRGBA32(), 0);
                    LiteWeather.DrawWater(0, Mathf.Max(0, Mathf.Round(y0)), Width, Height, top, bottom);
                    return;
                }
                var water = mr.gameObject.m_Components.FirstOrDefault(c => c.GetType().Name == "Water");
                float scale = 0.8f;
                if (water != null) { var f = water.GetType().GetField("reflectionScale"); if (f != null) scale = (float)f.GetValue(water); }
                // the reflection starts at the waterline (top of the quad) and fills to the bottom of the screen
                Native.knl_reflect((int)Mathf.Round(y0), Height, scale, mat.GetColor("_Color").ToRGBA32(), Time.time, 1.2f);
                float axis = cp.y + (Height / 2f - y0) / k;
                for (int i = 0; i < s_ReflectionItems.Count; i++)
                {
                    var reflected = s_ReflectionItems[s_ReflectionKeys[i].idx];
                    var matrix = reflected.m;
                    matrix.m10 *= -scale; matrix.m11 *= -scale; matrix.m12 *= -scale;
                    matrix.m13 = axis - (matrix.m13 - axis) * scale;
                    DrawSprite(reflected.sr, matrix, cp, k);
                }
                return;
            }
            var tint = mat != null && mat.m_ColorProps.ContainsKey("_Color") ? mat.GetColor("_Color") : Color.white;
            Color c00 = Color.white, c10 = Color.white, c01 = Color.white, c11 = Color.white;
            var cols = mesh.m_Colors;
            for (int i = 0; i < 4; i++)
            {
                var col = (i < cols.Length ? cols[i] : Color.white) * tint;
                bool left = scr[i].x < (x0 + x1) / 2f, top = scr[i].y < (y0 + y1) / 2f;
                if (left && top) c00 = col; else if (!left && top) c10 = col; else if (left) c01 = col; else c11 = col;
            }
            Native.knl_quad_gradient(x0, y0, x1, y1, c00.ToRGBA32(), c10.ToRGBA32(), c01.ToRGBA32(), c11.ToRGBA32(), 0);
        }

        public static int SavePng(string path, int scale) { return Native.knl_save_png(path, scale); }
    }
}


namespace KNL
{
    /// D3: off-screen enemy indicators. The original game shows ~14.2 world units at 16:9; we show
    /// 10 (D2 crop). Enemies in the cropped-away strips get a small purple chevron on that edge,
    /// at their (clamped) height. Overlay only: no game code is patched.
    /// Material-level shader parameters, cached on the Material until a property changes.
    public sealed class ShadeInfo
    {
        public bool power, recolor, additive;
        public float response = 1f;
        public Color overlay = new Color(0, 0, 0, 0), recolorA = Color.white, recolorB = Color.white;
        static readonly ShadeInfo Plain = new ShadeInfo();
        public static ShadeInfo Of(Material m)
        {
            if (m == null) return Plain;
            if (m.m_Shading != null) return m.m_Shading;
            var si = new ShadeInfo();
            string sh = m.m_Shader != null ? m.m_Shader.name : "";
            si.power = sh == "Custom/PowerSprite2" || sh == "Custom/AutoAnimate" || sh == "Custom/Lit Particle Cutout";
            float dst; bool hasDst = m.m_FloatProps.TryGetValue("DstBlend", out dst);
            si.additive = (hasDst && dst == 1f) || m.name.IndexOf("Additive", StringComparison.OrdinalIgnoreCase) >= 0
                || sh == "Custom/Reflected Light" || sh == "Custom/Directional" || sh == "Mobile/Particles/Additive";
            si.recolor = m.m_Keywords.Contains("RECOLOR_ON");
            Color c; float f;
            if (m.m_FloatProps.TryGetValue("_AmbientResponse", out f)) si.response = f;
            if (m.m_ColorProps.TryGetValue("_Overlay", out c)) si.overlay = c;
            if (m.m_ColorProps.TryGetValue("_RecolorA", out c)) si.recolorA = c;
            if (m.m_ColorProps.TryGetValue("_RecolorB", out c)) si.recolorB = c;
            m.m_Shading = si;
            return si;
        }
    }

    public static class EdgeIndicators
    {
        public static bool Enabled = true;
        public static float OriginalHalfWidth = 7.1f;      // 8 units tall at 16:9 -> 14.2 wide
        public static Color Purple = new Color(0.56f, 0.25f, 0.66f, 1f);
        internal static readonly List<Component> s_Enemies = new List<Component>();
        static Type s_Enemy, s_Damageable; static bool s_Looked;
        static System.Reflection.PropertyInfo s_IsDead;
        public static int LastLeft, LastRight;

        public static bool IsEnemy(Component c)
        {
            if (c == null) return false;
            if (!s_Looked)
            {
                s_Looked = true;
                var asm = World.GameAssembly("Assembly-CSharp");
                s_Enemy = asm != null ? asm.GetType("Enemy") : null;
                s_Damageable = asm != null ? asm.GetType("Damageable") : null;
                s_IsDead = s_Damageable != null ? s_Damageable.GetProperty("isDead") : null;
            }
            return s_Enemy != null && s_Enemy.IsInstanceOfType(c);
        }

        // Damageable marks death before its fade/destruction coroutine finishes. An active
        // corpse can therefore remain in the enemy registry after its visible sprite is gone.
        // Use the game's death state, rather than sprite alpha (live enemies can fade in).
        public static bool IsLivingEnemy(Component c)
        {
            if (c == null || c.m_Destroyed || !IsEnemy(c)) return false;
            var behaviour = c as Behaviour;
            if (behaviour != null && !behaviour.enabled) return false;
            var g = c.m_GameObject;
            if (g == null || g.m_Destroyed || !g.activeInHierarchy) return false;
            var damageable = s_Damageable != null ? g.GetComponent(s_Damageable) : null;
            return damageable == null || s_IsDead == null || !(bool)s_IsDead.GetValue(damageable, null);
        }

        public static void Draw(Vector3 cp, float k)
        {
            LastLeft = LastRight = 0;
            if (!Enabled) return;
            int count = s_Enemies.Count;
            if (count == 0) return;
            float halfView = RenderSystem.Width / 2f / k;
            float leftY = 0, rightY = 0;
            for (int i = 0; i < count; i++)
            {
                var c = s_Enemies[i];
                if (c == null || c.m_Destroyed) continue;
                var g = c.m_GameObject;
                if (g == null || g.m_Destroyed || !g.activeInHierarchy) continue;
                var p = g.m_Transform.position; float dx = p.x - cp.x;
                if (Mathf.Abs(dx) <= halfView || Mathf.Abs(dx) > OriginalHalfWidth) continue;
                if (!IsLivingEnemy(c)) continue;
                if (dx < 0) { LastLeft++; leftY = p.y; } else { LastRight++; rightY = p.y; }
            }
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * 6f);
            if (LastLeft > 0) Chevron(true, ScreenY(leftY, cp, k), LastLeft > 1 ? pulse : 0.85f);
            if (LastRight > 0) Chevron(false, ScreenY(rightY, cp, k), LastRight > 1 ? pulse : 0.85f);
        }
        static float ScreenY(float wy, Vector3 cp, float k)
        {
            float y = RenderSystem.Height / 2f - (wy + 0.5f - cp.y) * k;   // aim at the enemy's body, not its feet
            return Mathf.Clamp(y, 8f, RenderSystem.Height - 8f);
        }
        /// 4x7 px chevron pointing outward, 2 px from the edge.
        static void Chevron(bool left, float cy, float alpha)
        {
            var c = Purple; c.a = alpha; uint col = c.ToRGBA32();
            int[] widths = { 1, 2, 3, 4, 3, 2, 1 };
            for (int i = 0; i < widths.Length; i++)
            {
                float y = Mathf.Round(cy) - 3 + i, w = widths[i];
                float x0 = left ? 2f + (4 - w) : RenderSystem.Width - 6f;   // tip faces outward: '<' left, '>' right
                Native.knl_quad_gradient(x0, y, x0 + w, y + 1, col, col, col, col, 0);
            }
        }
    }
}
