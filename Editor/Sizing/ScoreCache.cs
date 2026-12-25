using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Narazaka.VRChat.Jnto.Editor.Imaging;
using Narazaka.VRChat.Jnto.Editor.Sizing;

namespace Narazaka.VRChat.Jnto.Editor.Sizing
{
    /// <summary>描画で測った違いと、時間のかかる圧縮結果の永続キャッシュ。</summary>
    public sealed class ScoreCache
    {
        public const string DefaultDirectory = "Library/Jnto";

        static readonly ulong SessionSalt = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0);

        readonly string _directory;
        readonly Dictionary<ulong, float> _scores = new Dictionary<ulong, float>();
        bool _dirty;

        string ScoresPath => Path.Combine(_directory, "scores.bin");

        ScoreCache(string directory) => _directory = directory;

        public static ScoreCache Load(string directory)
        {
            var cache = new ScoreCache(directory);
            if (!File.Exists(cache.ScoresPath)) return cache;
            var bytes = File.ReadAllBytes(cache.ScoresPath);
            for (int i = 0; i + 12 <= bytes.Length; i += 12)
                cache._scores[BitConverter.ToUInt64(bytes, i)] = BitConverter.ToSingle(bytes, i + 8);
            return cache;
        }

        public static void Clear(string directory)
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        public bool TryGet(ulong key, out float score) => _scores.TryGetValue(key, out score);

        public void Set(ulong key, float score)
        {
            _scores[key] = score;
            _dirty = true;
        }

        public void Save()
        {
            if (!_dirty) return;
            Directory.CreateDirectory(_directory);
            using (var w = new BinaryWriter(File.Create(ScoresPath)))
                foreach (var kv in _scores)
                {
                    w.Write(kv.Key);
                    w.Write(kv.Value);
                }
            _dirty = false;
        }

        string BlobPath(ulong key) => Path.Combine(_directory, "blobs", key.ToString("x16") + ".bin");

        public byte[] LoadBlob(ulong key) => File.Exists(BlobPath(key)) ? File.ReadAllBytes(BlobPath(key)) : null;

        public void StoreBlob(ulong key, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BlobPath(key)));
            File.WriteAllBytes(BlobPath(key), data);
        }

        public static ulong Combine(params ulong[] values)
        {
            var h = new XxHash64();
            foreach (var v in values) h.Append(BitConverter.GetBytes(v));
            return h.GetCurrentHashAsUInt64();
        }

        public static ulong Hash(byte[] data)
        {
            var h = new XxHash64();
            h.Append(data);
            return h.GetCurrentHashAsUInt64();
        }

        public static ulong Hash(string s) => Hash(System.Text.Encoding.UTF8.GetBytes(s ?? ""));

        /// <summary>テクスチャの中身のハッシュ。中身を読めないものは、このセッションだけで有効な値になる。</summary>
        public static ulong ContentHash(Texture t)
        {
            if (t == null) return 0;
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(t, out var guid, out long localId))
                return Hash($"{guid}:{localId}:{AssetDatabase.GetAssetDependencyHash(AssetDatabase.GUIDToAssetPath(guid))}");
            if (t is Texture2D t2)
            {
                var raw = TextureShrinker.RawData(t2);
                if (raw.Length > 0) return Combine(Hash(raw), (ulong)t2.width, (ulong)t2.height, (ulong)t2.format, t2.isDataSRGB ? 1UL : 0UL);
            }
            return Combine(SessionOnlyHash(t), t.updateCount);
        }

        /// <summary>中身を読めないもの用の、このセッションだけで有効なハッシュ。</summary>
        public static ulong SessionOnlyHash(UnityEngine.Object o) => Combine(SessionSalt, (ulong)(uint)o.GetInstanceID());
    }
}
