using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Narazaka.VRChat.Jnto.Editor.Imaging
{
    /// <summary>1 つの状態を前後左右から描いた絵。</summary>
    public sealed class Shots : IDisposable
    {
        internal struct View
        {
            /// <summary>近くで見た細かさ。左下の Width×Height だけを使う。</summary>
            public RenderTexture Near;
            /// <summary>約 1.2m 離れて見た細かさ。</summary>
            public RenderTexture Far;
            public int Width, Height;
            public float Bottom, MetersPerPixel;
        }

        internal View[] Views;
        internal RenderStage Stage;

        public void Dispose()
        {
            if (Views == null) return;
            foreach (var v in Views)
            {
                Stage.Return(v.Near);
                RenderTexture.ReleaseTemporary(v.Far);
            }
            Views = null;
        }
    }

    /// <summary>
    /// アバターの部位の写しをプレビューシーンに置き、指定した素材で描いて違いを測る。
    /// アバター本体と開いているシーンには触れない。
    /// </summary>
    public sealed class RenderStage : IDisposable
    {
        const float PixelsPerCm = 38f;
        const int MaxPixels = 8192;
        const int SizeUnit = 64;
        const int Downscale = 4;
        const int FarBlocks = 100;
        const int NearBlocks = 30;
        /// <summary>近くの崩れ 3 が、離れて見た違い 2.15 と同じ重さ。</summary>
        const float NearScale = 2.15f / 3f;
        const int SpotBlocks = 4;
        /// <summary>1cm 四方ほどの狭い所の崩れ 4.3 が、離れて見た違い 2.15 と同じ重さ。</summary>
        const float SpotScale = 2.15f / 4.3f;
        const float FootWeight = 0.4f;
        /// <summary>動く発光や点滅を止める時刻。1 秒周期の点滅が最も明るい。</summary>
        const float MaterialTime = 0.5f;

        static readonly float[] Yaws = { 180f, 0f, 90f, 270f };

        class Part
        {
            public MeshRenderer Renderer;
            public Mesh Mesh;
            public bool OwnsMesh;
        }

        readonly Scene _scene;
        readonly Camera _camera;
        readonly Light _light;
        readonly Vector3 _rootPosition;
        readonly Quaternion _rootRotation;
        readonly List<Part> _parts = new List<Part>();
        readonly List<RenderTexture> _nearFree = new List<RenderTexture>();
        RenderTexture _target;

        /// <summary>腰の高さ (m)。これより下の近くの崩れを、足元へ向けて軽く見る。0 なら高さで変えない。</summary>
        public float HipHeight;
        bool _disposed;

        public RenderStage(Transform root)
        {
            _rootPosition = root.position;
            _rootRotation = root.rotation;
            _scene = EditorSceneManager.NewPreviewScene();

            _light = NewObject("Light").AddComponent<Light>();
            _light.type = LightType.Directional;

            _camera = NewObject("Camera").AddComponent<Camera>();
            _camera.scene = _scene;
            _camera.enabled = false;
            _camera.allowHDR = false;
            _camera.orthographic = true;
            _camera.nearClipPlane = 0.05f;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.7f, 0.78f, 0.81f);
            EditorUtility.SetCameraAnimateMaterials(_camera, true);
            EditorUtility.SetCameraAnimateMaterialsTime(_camera, MaterialTime);

            WithStageLighting(() =>
            {
                RenderSettings.ambientMode = AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(0.25f, 0.25f, 0.25f);
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            });
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var p in _parts)
                if (p.OwnsMesh) Object.DestroyImmediate(p.Mesh);
            _parts.Clear();
            DestroyTargets();
            EditorSceneManager.ClosePreviewScene(_scene);
        }

        /// <summary>部位を今の姿勢で写し、番号を返す。描けないものは -1。</summary>
        public int Add(Renderer source)
        {
            Mesh mesh;
            bool ownsMesh = false;
            if (source is SkinnedMeshRenderer skinned && skinned.sharedMesh != null)
            {
                mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                skinned.BakeMesh(mesh, true);
                mesh.RecalculateBounds();
                ownsMesh = true;
            }
            else if (source is MeshRenderer && source.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null)
                mesh = filter.sharedMesh;
            else
                return -1;

            var o = NewObject(source.name);
            var toRoot = Quaternion.Inverse(_rootRotation);
            o.transform.SetPositionAndRotation(toRoot * (source.transform.position - _rootPosition), toRoot * source.transform.rotation);
            o.transform.localScale = source.transform.lossyScale;
            o.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = o.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            _parts.Add(new Part { Renderer = renderer, Mesh = mesh, OwnsMesh = ownsMesh });
            DestroyTargets();
            return _parts.Count - 1;
        }

        public Mesh MeshOf(int part) => _parts[part].Mesh;

        public Matrix4x4 MatrixOf(int part) => _parts[part].Renderer.transform.localToWorldMatrix;

        /// <summary>指定した部位だけを、指定した素材で描く。</summary>
        public Shots Shoot(IReadOnlyList<(int part, Material[] materials)> scene)
        {
            var bounds = _parts[scene[0].part].Renderer.bounds;
            foreach (var (part, materials) in scene)
            {
                var r = _parts[part].Renderer;
                r.sharedMaterials = materials;
                r.enabled = true;
                bounds.Encapsulate(r.bounds);
            }
            try
            {
                var views = new Shots.View[Yaws.Length];
                WithStageLighting(() =>
                {
                    for (int i = 0; i < Yaws.Length; i++) views[i] = RenderView(bounds, Yaws[i]);
                });
                return new Shots { Views = views, Stage = this };
            }
            finally
            {
                foreach (var (part, _) in scene)
                {
                    _parts[part].Renderer.enabled = false;
                    _parts[part].Renderer.sharedMaterials = Array.Empty<Material>();
                }
            }
        }

        /// <summary>離れて見た色の違いと、近くで見た模様や輪郭の崩れの、大きいほう。</summary>
        public static float Difference(Shots a, Shots b)
        {
            var far = new List<float>();
            var near = new List<float>();
            for (int i = 0; i < a.Views.Length; i++)
            {
                var v = a.Views[i];
                AddBlocks(far, v.Far, b.Views[i].Far, v.Far.width, v.Far.height, JntoShader.PassDifference);
                JntoShader.Material.SetVector("_Height", new Vector4(v.Bottom, v.MetersPerPixel, a.Stage.HipHeight, FootWeight));
                AddBlocks(near, v.Near, b.Views[i].Near, v.Width, v.Height, JntoShader.PassDetail);
            }
            return Mathf.Max(MeanOfTop(far, FarBlocks), MeanOfTop(near, NearBlocks) * NearScale, MeanOfTop(near, SpotBlocks) * SpotScale);
        }

        static void AddBlocks(List<float> values, Texture a, Texture b, int width, int height, int pass)
        {
            int w = width / JntoShader.BlockSize, h = height / JntoShader.BlockSize;
            var material = JntoShader.Material;
            material.SetTexture("_A", a);
            material.SetTexture("_B", b);
            var active = RenderTexture.active;
            var blocks = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(null, blocks, material, pass);
            RenderTexture.active = blocks;
            var read = new Texture2D(w, h, TextureFormat.RFloat, false, true);
            read.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            foreach (var v in read.GetRawTextureData<float>())
                if (v > 0f) values.Add(v);
            Object.DestroyImmediate(read);
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(blocks);
        }

        /// <summary>大きいほうから count 個の合計を count で割った値。</summary>
        static float MeanOfTop(List<float> values, int count)
        {
            values.Sort();
            float sum = 0f;
            for (int i = Mathf.Max(0, values.Count - count); i < values.Count; i++) sum += values[i];
            return sum / count;
        }

        Shots.View RenderView(Bounds bounds, float yaw)
        {
            float pixelsPerCm = PixelsPerCmFor(bounds);
            float width = yaw % 180f == 0f ? bounds.size.x : bounds.size.z, depth = yaw % 180f == 0f ? bounds.size.z : bounds.size.x;
            int w = Pixels(width, pixelsPerCm), h = Pixels(bounds.size.y, pixelsPerCm);

            var rotation = Quaternion.Euler(0f, yaw, 0f);
            float distance = Mathf.Max(5f, depth + 1f);
            _camera.transform.SetPositionAndRotation(bounds.center - rotation * Vector3.forward * distance, rotation);
            _camera.farClipPlane = distance * 4f;
            _camera.orthographicSize = h / pixelsPerCm / 200f;
            _light.transform.rotation = rotation * Quaternion.Euler(30f, 35f, 0f);

            var target = Target();
            _camera.targetTexture = target;
            _camera.pixelRect = new Rect(0f, 0f, w, h);
            _camera.Render();
            _camera.targetTexture = null;
            var far = RenderTexture.GetTemporary(w / Downscale, h / Downscale, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Graphics.Blit(target, far, JntoShader.Material, JntoShader.PassAverage4);
            var near = RentNear(yaw % 180f == 0f);
            CopyRegion(target, near, w, h);
            return new Shots.View { Near = near, Far = far, Width = w, Height = h, Bottom = bounds.center.y - _camera.orthographicSize, MetersPerPixel = 0.01f / pixelsPerCm };
        }

        static void CopyRegion(RenderTexture from, RenderTexture to, int width, int height)
        {
            var active = RenderTexture.active;
            var material = JntoShader.Material;
            material.SetTexture("_MainTex", from);
            Graphics.SetRenderTarget(to);
            GL.Viewport(new Rect(0, 0, width, height));
            GL.PushMatrix();
            GL.LoadOrtho();
            material.SetPass(JntoShader.PassCopy);
            GL.Begin(GL.QUADS);
            GL.Vertex3(0, 0, 0);
            GL.Vertex3(0, 1, 0);
            GL.Vertex3(1, 1, 0);
            GL.Vertex3(1, 0, 0);
            GL.End();
            GL.PopMatrix();
            RenderTexture.active = active;
        }

        static float PixelsPerCmFor(Bounds bounds) => Mathf.Min(PixelsPerCm, MaxPixels / (Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) * 100f + 2f));

        static int Pixels(float meters, float pixelsPerCm) => Mathf.Clamp(Mathf.CeilToInt((meters * 100f + 2f) * pixelsPerCm / SizeUnit) * SizeUnit, SizeUnit, MaxPixels);

        /// <summary>
        /// 全部位が入る描画先。解放した描画先の GPU メモリはフレームの終わりまで戻らないので、
        /// 大きさの違う描画先を作らず、これ 1 枚の一部に描く。
        /// </summary>
        RenderTexture Target()
        {
            if (_target != null) return _target;
            var size = AllBounds().size;
            return _target = Create(Mathf.Max(size.x, size.z), size.y, 24);
        }

        /// <summary>近くの絵の置き場。Target と同じ理由で、向きごとに決まった大きさのものを使い回す。</summary>
        RenderTexture RentNear(bool front)
        {
            var size = AllBounds().size;
            float width = front ? size.x : size.z;
            int index = _nearFree.FindIndex(t => t.width == Pixels(width, PixelsPerCm));
            if (index < 0) return Create(width, size.y, 0);
            var near = _nearFree[index];
            _nearFree.RemoveAt(index);
            return near;
        }

        internal void Return(RenderTexture near)
        {
            if (_disposed) Object.DestroyImmediate(near);
            else _nearFree.Add(near);
        }

        void DestroyTargets()
        {
            foreach (var t in _nearFree) Object.DestroyImmediate(t);
            _nearFree.Clear();
            if (_target != null) Object.DestroyImmediate(_target);
        }

        Bounds AllBounds()
        {
            var bounds = _parts[0].Renderer.bounds;
            foreach (var p in _parts) bounds.Encapsulate(p.Renderer.bounds);
            return bounds;
        }

        /// <summary>MSAA は使わない。両面を描く素材の輪郭が、描くたびに変わるため。</summary>
        static RenderTexture Create(float width, float height, int depth)
        {
            int w = Pixels(width, PixelsPerCm), h = Pixels(height, PixelsPerCm);
            var t = new RenderTexture(w, h, depth, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave };
            if (!t.Create()) throw new InvalidOperationException($"[JNTO] Failed to create a {w}x{h} render target. Free GPU memory and try again.");
            return t;
        }

        /// <summary>このシーンの環境光で、シェーダーのコンパイルを待ちながら実行する。</summary>
        void WithStageLighting(Action action)
        {
            bool async = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            Unsupported.SetOverrideLightingSettings(_scene);
            try { action(); }
            finally
            {
                Unsupported.RestoreOverrideLightingSettings();
                ShaderUtil.allowAsyncCompilation = async;
            }
        }

        GameObject NewObject(string name)
        {
            var o = new GameObject(name);
            SceneManager.MoveGameObjectToScene(o, _scene);
            return o;
        }
    }
}
