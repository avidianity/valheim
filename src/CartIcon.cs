using UnityEngine;

namespace ValheimQoL
{
    internal static class CartIcon
    {
        private static readonly string[] rows = {
            "................",
            "................",
            "#############...",
            "#wwwwwwwwwww#...",
            "#wwwwwwwwwww#...",
            ".#wwwwwwwww#....",
            ".#wwwwwwwww#..##",
            ".#wwwwwwwww###w#",
            "..#wwwwwwwwww##.",
            "..############..",
            "...#ww#..#ww#...",
            "..#wwww##wwww#..",
            "..#wwww##wwww#..",
            "...#ww#..#ww#...",
            "....##....##....",
            "................"
        };
        private static readonly string[] boatRows = {
            ".......##.......",
            "......#ww#......",
            ".....#www#......",
            "....#wwww##.....",
            "...#wwwww#w#....",
            "..#wwwwww#ww#...",
            ".#wwwwwww#www#..",
            "#wwwwwwww#wwww#.",
            "################",
            ".......##.......",
            "################",
            "#wwwwwwwwwwwwww#",
            ".#wwwwwwwwwwww#.",
            "..#wwwwwwwwww#..",
            "...##########...",
            "................"
        };

        internal static Sprite Create(bool boat)
        {
            var rows = boat ? boatRows : CartIcon.rows;
            int side = rows.Length;
            var pixels = new Color32[side * side];
            for (int y = 0; y < rows.Length; ++y)
                for (int x = 0; x < rows[y].Length; ++x)
                    pixels[(side - 1 - y) * side + x] = ColorOf(rows[y][x]);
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
                case '#': return new Color32(0, 0, 0, 255);
                case 'w': return new Color32(255, 255, 255, 255);
                default: return new Color32();
            }
        }
    }
}
