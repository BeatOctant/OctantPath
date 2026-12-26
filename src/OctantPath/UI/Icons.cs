using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OctantPath.UI
{
    // ボタンの絵。OctantPath が自分で描いた白一色の絵（細めの線、角は尖らせる）（UI/Icons/*.png）を MOD に同梱して使う。
    // 見た目はゲームの絵（白一色・太い線）に揃えるが、ゲームの絵は写さず借りもしない（ライセンスをきれいに保つ。2026-10-16）。
    // 読めなかったら null を返し、呼ぶ側は文字の記号に戻す
    internal static class Icons
    {
        public const string Swap = "swap";
        public const string Play = "play";
        public const string Discard = "discard";
        public const string Add = "add";
        public const string StatusReady = "status-ready";
        public const string StatusWaiting = "status-waiting";
        public const string Trial = "trial";
        public const string Kept = "kept";
        public const string Good = "good";
        public const string GoodOn = "good-on";
        public const string Bad = "bad";
        public const string BadOn = "bad-on";
        public const string Favorite = "favorite";
        public const string FavoriteOn = "favorite-on";

        private static readonly Dictionary<string, UnityEngine.Sprite> Loaded = new Dictionary<string, UnityEngine.Sprite>();

        public static UnityEngine.Sprite Find(string name)
        {
            if (Loaded.TryGetValue(name, out var sprite) && sprite != null)
            {
                return sprite;
            }
            using (var stream = typeof(Icons).Assembly.GetManifestResourceStream($"OctantPath.Icons.{name}.png"))
            {
                if (stream == null)
                {
                    Plugin.Log.Warn($"[icons] {name}.png is not in the MOD; using the text symbol");
                    return null;
                }
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    sprite = BeatSaberMarkupLanguage.Utilities.LoadSpriteRaw(memory.ToArray());
                }
            }
            Loaded[name] = sprite;
            return sprite;
        }

        public const string BeatSaverVotingUpvote = "Upvote";
        public const string BeatSaverVotingDownvote = "Downvote";

        private static readonly Dictionary<string, UnityEngine.Sprite> Borrowed = new Dictionary<string, UnityEngine.Sprite>();

        // BeatSaverVoting の投票の絵を、ゲームに入っている BeatSaverVoting.dll から読む（OctantPath には同梱しない）。
        // 中の絵の名前は BeatSaverVoting の公開の口ではないので、見つからないか読めなければ null を返し、呼ぶ側は自分の絵に戻す。
        // 絵は縦長の枠の中に描かれているので、透けていない部分だけを切り出す
        public static UnityEngine.Sprite FromBeatSaverVoting(string name)
        {
            if (Borrowed.TryGetValue(name, out var cached))
            {
                return cached;
            }
            UnityEngine.Sprite sprite = null;
            try
            {
                var assembly = System.AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "BeatSaverVoting");
                using (var stream = assembly?.GetManifestResourceStream($"BeatSaverVoting.Icons.{name}.png"))
                {
                    if (assembly != null && stream == null)
                    {
                        Plugin.Log.Warn($"[icons] BeatSaverVoting has no {name} icon; using OctantPath's");
                    }
                    if (stream != null)
                    {
                        using (var memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            var texture = BeatSaberMarkupLanguage.Utilities.LoadTextureRaw(memory.ToArray());
                            if (texture != null)
                            {
                                sprite = UnityEngine.Sprite.Create(texture, OpaqueRect(texture), new UnityEngine.Vector2(0.5f, 0.5f), 100f);
                            }
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.Warn($"[icons] BeatSaverVoting's {name} icon could not be read; using OctantPath's: {ex.Message}");
                sprite = null;
            }
            Borrowed[name] = sprite;
            return sprite;
        }

        // 透けていない画素を囲む四角。全部透けていれば絵全体
        private static UnityEngine.Rect OpaqueRect(UnityEngine.Texture2D texture)
        {
            var pixels = texture.GetPixels32();
            int minX = texture.width, minY = texture.height, maxX = -1, maxY = -1;
            for (var y = 0; y < texture.height; y++)
            {
                for (var x = 0; x < texture.width; x++)
                {
                    if (pixels[y * texture.width + x].a == 0)
                    {
                        continue;
                    }
                    minX = System.Math.Min(minX, x);
                    maxX = System.Math.Max(maxX, x);
                    minY = System.Math.Min(minY, y);
                    maxY = System.Math.Max(maxY, y);
                }
            }
            return maxX < 0 ? new UnityEngine.Rect(0, 0, texture.width, texture.height) : new UnityEngine.Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }
    }
}
