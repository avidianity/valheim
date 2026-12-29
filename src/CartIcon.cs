using UnityEngine;

namespace ValheimQoL
{
    internal static class CartIcon
    {
        // Transparent pixel art. The pale rim and dark outline keep the
        // silhouette readable against both forest and snow.
        private static readonly string[] rows = {
            "......####....####......",
            ".....#eeee####eeee#.....",
            "....#eaabaeeeeaaabe#....",
            "....#ebabbaababbabe#....",
            "..####################..",
            "..#eeeeeeeeeeeeeeeeee#..",
            "..#bba#aaaaaaaaaa#abb#..",
            "...#ba#bbbbbbbbbb#ab#...",
            "...#ea#aaaaaaaaaa#ae#...",
            "....#b#bbbbbbbbbb#b#....",
            "....####################",
            "....#eeeeeeeeeeeeeeeeee#",
            "....####################",
            ".....##eee##..##eee##...",
            "....#ee###ee##ee###ee#..",
            "....#e##a##e##e##a##e#..",
            "....#e#aea#e##e#aea#e#..",
            "....#e##a##e##e##a##e#..",
            "....#ee###ee##ee###ee#..",
            ".....##eee##..##eee##...",
            ".......###......###....."
        };

        internal static Sprite Create()
        {
            const int side = 24;
            var pixels = new Color32[side * side];
            for (int y = 0; y < rows.Length; ++y)
                for (int x = 0; x < rows[y].Length; ++x)
                    pixels[(side - 2 - y) * side + x] = ColorOf(rows[y][x]);
            var texture = new Texture2D(side, side, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return Sprite.Create(texture, new Rect(0, 0, side, side), new Vector2(0.5f, 0.5f),
                100f, 0, SpriteMeshType.FullRect);
        }

        private static Color32 ColorOf(char c)
        {
            switch (c)
            {
                case '#': return new Color32(34, 21, 18, 255);
                case 'e': return new Color32(255, 241, 176, 255);
                case 'a': return new Color32(255, 174, 45, 255);
                case 'b': return new Color32(170, 76, 25, 255);
                default: return new Color32();
            }
        }
    }
}
