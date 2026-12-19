using System;

namespace SceneReplay.LowPoly
{
    /// <summary>Composes independently editable, floor-aligned building and furniture parts in metres.</summary>
    public static class LowPolyParametricModels
    {
        private static readonly ForgeColor Wood = new(0.38f, 0.16f, 0.065f);
        private static readonly ForgeColor Dark = new(0.10f, 0.045f, 0.024f);
        private static readonly ForgeColor Slate = new(0.05f, 0.115f, 0.16f);
        private static readonly ForgeColor Glass = new(0.30f, 0.58f, 0.66f);

        /// <summary>Builds a house, bookshelf, table or chair with stable IDs. Zero uses template defaults.</summary>
        public static ShapeDefinition Create(string kind, float width = 0, float height = 0, float depth = 0,
            int rows = 0, int bays = 0)
        {
            if (kind != "house" && kind != "bookshelf" && kind != "table" && kind != "chair") return null;
            bool house = kind == "house", shelf = kind == "bookshelf", chair = kind == "chair";
            float w = width == 0 ? house ? 8 : shelf ? 1.6f : chair ? 0.5f : 1.6f : width;
            float h = height == 0 ? house ? 7 : shelf ? 2 : chair ? 1 : 0.75f : height;
            float d = depth == 0 ? house ? 5 : shelf ? 0.36f : chair ? 0.52f : 0.85f : depth;
            if (!(w >= 0.25f && h >= 0.25f && d >= 0.15f && w <= 200 && h <= 200 && d <= 200))
                throw new ArgumentException("shape.template.dimensions: check finite dimensions in metres.");
            if (!house && !shelf && (rows != 0 || bays != 0))
                throw new ArgumentException("shape.template.grid: rows and bays are for houses and shelves.");
            if (rows == 0) rows = house ? 2 : 5;
            if (bays == 0) bays = house ? 3 : 2;
            if (rows < 1 || rows > 24 || bays < 1 || bays > 24)
                throw new ArgumentException("shape.template.grid: use 1 to 24 rows and bays.");

            ShapeNode root = new(kind, kind, ShapeTypes.Group);
            ShapeNode Box(string id, string role, float x, float y, float z, float sx, float sy, float sz, ForgeColor color)
            {
                var part = new ShapeNode(kind + "." + id, role, LowPolyShapeTypes.Cube);
                part.Transform.Position = new(x, y, z);
                part.Transform.Scale = new(sx, sy, sz);
                part.Appearance.HasColorOverride = true;
                part.Appearance.Color = color;
                part.Appearance.ColorRole = role;
                root.Add(part);
                return part;
            }

            float t = Math.Min(w, Math.Min(h, d)) * 0.08f;
            if (house)
            {
                float body = h * 0.82f, floor = body / rows, bay = w * 0.9f / bays;
                if (floor < 1.8f || bay < 0.75f || d < 1)
                    throw new ArgumentException("shape.template.house: increase floor height, bay width or depth.");
                float face = -d * 0.44f, trim = Math.Min(0.08f, d * 0.02f);
                Box("walls", "wall", 0, body / 2, 0, w * 0.9f, body, d * 0.88f, new(0.84f, 0.71f, 0.51f));
                var roof = Box("roof", "roof", 0, body + h * 0.09f, 0, w, h * 0.18f, d, Slate);
                roof.Type = LowPolyShapeTypes.Frustum;
                roof.Parameters[LowPolyShapeParameters.TopDepth] = 0.08f;
                roof.Parameters[LowPolyShapeParameters.TopWidth] = 0.78f;
                for (int r = 0; r < rows; r++)
                {
                    Box($"beam.{r}", "beam", 0, floor * (r + 0.965f), face - trim / 2,
                        w * 0.91f, floor * 0.07f, trim, Dark);
                    for (int b = 0; b < bays; b++)
                    {
                        float x = (b + 0.5f - bays / 2f) * bay;
                        bool door = r == 0 && b == bays / 2;
                        string role = door ? "door" : "window";
                        string prefix = $"{role}.{r}.{b}";
                        float y = floor * (r + (door ? 0.39f : 0.5f));
                        float sy = floor * (door ? 0.78f : 0.5f);
                        Box(prefix, role, x, y, face - trim / 2, bay * 0.62f, sy, trim, Dark);
                        Box(prefix + ".panel", door ? "door.panel" : "glass", x, y, face - trim * 1.5f,
                            bay * 0.54f, sy * 0.88f, trim, door ? Wood : Glass);
                        if (!door) Box(prefix + ".divider", "mullion", x, y, face - trim * 2.5f,
                            bay * 0.035f, sy * 0.88f, trim, Dark);
                    }
                }
            }
            else if (shelf)
            {
                t = Math.Min(t, 0.035f);
                float bw = (w - t * (bays + 1)) / bays, rh = (h - t * (rows + 1)) / rows;
                if (bw < 0.1f || rh < 0.1f) throw new ArgumentException("shape.template.shelf: compartments are too small.");
                for (int b = 0; b <= bays; b++)
                    Box($"post.{b}", "post", -w/2 + t/2 + b * (bw+t), h/2, 0, t, h, d, Dark);
                for (int r = 0; r <= rows; r++)
                    for (int b = 0; b < bays; b++)
                        Box($"shelf.{r}.{b}", "shelf", -w/2 + t + bw/2 + b * (bw+t),
                            t/2 + r * (rh+t), 0, bw, t, d, Wood);
            }
            else
            {
                float seat = chair ? h * 0.46f : h;
                Box(chair ? "seat" : "top", chair ? "seat" : "tabletop", 0, seat - t/2, 0, w, t, d, Wood);
                for (int i = 0; i < 4; i++)
                    Box($"leg.{i}", "leg", (i % 2 == 0 ? -1 : 1) * (w/2 - t),
                        (seat-t)/2, (i < 2 ? -1 : 1) * (d/2 - t), t, seat-t, t, Dark);
                if (chair)
                {
                    for (int i = 0; i < 2; i++)
                        Box($"upright.{i}", "upright", (i == 0 ? -1 : 1) * (w/2-t),
                            (h+seat)/2, d/2-t, t, h-seat, t, Dark);
                    Box("back", "backrest", 0, h - (h-seat)/4, d/2-t, w-3*t, (h-seat)/2, t, Wood);
                }
            }
            var result = new ShapeDefinition(kind, root);
            new ShapeDefinitionValidator().Validate(result);
            return result;
        }
    }
}
