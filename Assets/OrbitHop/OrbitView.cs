using System;
using System.Collections.Generic;
using UnityEngine;

namespace OrbitHop
{
    internal sealed class OrbitView : IDisposable
    {
        private const int GuideDots = 11;
        private const double FirstDotTime = .052;
        private const double DotInterval = .040;
        public const double GuideDuration = FirstDotTime + (GuideDots - 1) * DotInterval;

        private static readonly Color Ink = new(.035f, .058f, .125f);
        private static readonly Color Paper = new(.92f, .96f, 1f);
        private static readonly Color Muted = new(.62f, .73f, .88f);
        private static readonly Color Mint = new(.49f, .95f, .85f);
        private static readonly Color Orange = new(1f, .56f, .26f);
        private readonly List<UnityEngine.Object> assets = new();
        private readonly Transform root;
        private readonly Sprite[] planets = new Sprite[3];
        private readonly Sprite[] astronautFrames = new Sprite[3];
        private readonly SpriteRenderer astronaut;
        private readonly SpriteRenderer background;
        private readonly SpriteRenderer[] stars = new SpriteRenderer[104];
        private readonly Vector2[] starPositions = new Vector2[104];
        private readonly SpriteRenderer[] dots = new SpriteRenderer[GuideDots];
        private readonly SpriteRenderer[] trail = new SpriteRenderer[16];
        private readonly Vector2[] trailPositions = new Vector2[16];
        private readonly SpriteRenderer landingRing;
        private readonly float width;
        private readonly float height;
        private int trailCount;
        private float nextTrail;
        private float landingAge = 1;
        private float stride;
        private GUIStyle left;
        private GUIStyle center;
        private GUIStyle right;

        public OrbitView(Transform camera, float width, float halfHeight)
        {
            this.width = width;
            height = halfHeight * 2;
            root = new GameObject("Orbit Hop world").transform;
            root.SetParent(camera.parent, false);
            var palettes = new[]
            {
                (new Color(.32f, .72f, 1f), new Color(.15f, .35f, .66f)),
                (new Color(.42f, 1f, .84f), new Color(.14f, .43f, .46f)),
                (new Color(.72f, .66f, 1f), new Color(.34f, .24f, .58f))
            };
            for (int i = 0; i < palettes.Length; i++)
            {
                var palette = palettes[i];
                planets[i] = CreateSprite(128, 128, new Vector2(.5f, .5f),
                    (x, y) => PlanetPixel(x, y, palette.Item1, palette.Item2));
            }

            for (int i = 0; i < astronautFrames.Length; i++)
            {
                float step = (i - 1) * .43f;
                astronautFrames[i] = CreateSprite(88, 112, new Vector2(.5f, .08f), (x, y) => AstronautPixel(x, y, step));
            }

            var glow = CreateSprite(32, 32, new Vector2(.5f, .5f), (x, y) =>
                new Color(1, 1, 1, Mathf.Pow(Mathf.Clamp01(1 - new Vector2(x, y).magnitude), 1.7f)));
            var ring = CreateSprite(64, 64, new Vector2(.5f, .5f), (x, y) =>
                new Color(1, 1, 1, Cover(Mathf.Abs(new Vector2(x, y).magnitude - .82f) - .06f, .04f)));
            var sky = CreateSprite(96, 160, new Vector2(.5f, .5f), (x, y) =>
            {
                float haze = Mathf.Exp(-((x + y * .47f) * (x + y * .47f) * 4 + (y - .14f) * (y - .14f)));
                return Color.Lerp(new Color(.018f, .028f, .073f), new Color(.075f, .105f, .23f), haze * .76f);
            });
            background = MakeSprite("Sky", sky, -20);
            // CreateSprite uses the horizontal resolution for its pixels-per-unit.
            background.transform.localScale = new Vector3(width, height * 96 / 160, 1);

            var random = new System.Random(3957);
            for (int i = 0; i < stars.Length; i++)
            {
                starPositions[i] = new Vector2(((float)random.NextDouble() - .5f) * width,
                    (float)random.NextDouble() * height);
                float size = i % 13 == 0 ? .14f : .043f + (float)random.NextDouble() * .065f;
                stars[i] = MakeSprite("Star", glow, -10);
                stars[i].transform.localScale = Vector3.one * size;
                stars[i].color = new Color(.65f, .81f, 1, i % 13 == 0 ? .94f : .30f + (float)random.NextDouble() * .51f);
            }

            for (int i = 0; i < dots.Length; i++)
                dots[i] = MakeSprite("Trajectory dot", glow, 1);
            for (int i = 0; i < trail.Length; i++)
                trail[i] = MakeSprite("Jump trail", glow, 3);
            landingRing = MakeSprite("Landing pulse", ring, 4);
            astronaut = MakeSprite("Astronaut", astronautFrames[1], 5);
            astronaut.transform.localScale = Vector3.one * .73f;
        }

        public GameObject CreatePlanet(Planet planet)
        {
            SpriteRenderer renderer = MakeSprite("Planet", planets[planet.Palette], 0);
            renderer.transform.position = planet.Center;
            renderer.transform.localScale = Vector3.one * (2 * planet.Radius / .78f);
            return renderer.gameObject;
        }

        public void ResetEffects()
        {
            trailCount = 0;
            nextTrail = 0;
            landingAge = 1;
            stride = 0;
        }

        public void BeginTrail(Vector2 position)
        {
            trailCount = 1;
            trailPositions[0] = position;
            nextTrail = .017f;
        }

        public void Land(Vector2 position)
        {
            landingAge = 0;
            landingRing.transform.position = position;
        }

        public void DrawWorld(float cameraY, Vector2 position, Vector2 up, int direction,
            float speed, bool airborne, bool ended, bool showGuide, FlightPath flight, double flightTime)
        {
            background.transform.position = new Vector3(0, cameraY, 0);
            for (int i = 0; i < stars.Length; i++)
            {
                Vector2 star = starPositions[i];
                float parallax = i % 3 == 0 ? .19f : .31f;
                float y = Mathf.Repeat(star.y - cameraY * parallax, height) - height / 2;
                stars[i].transform.position = new Vector3(star.x, cameraY + y, 0);
            }

            astronaut.transform.position = position;
            astronaut.transform.rotation = Quaternion.Euler(0, 0, Mathf.Atan2(-up.x, up.y) * Mathf.Rad2Deg);
            astronaut.flipX = direction > 0;
            if (!airborne && !ended)
                stride += Time.deltaTime * speed * 8;
            astronaut.sprite = astronautFrames[airborne ? 1 : Mathf.FloorToInt(Mathf.Repeat(stride, 2)) * 2];

            for (int i = 0; i < dots.Length; i++)
            {
                SpriteRenderer dot = dots[i];
                double time = FirstDotTime + i * DotInterval;
                dot.enabled = showGuide && time <= flight.Duration;
                if (!dot.enabled)
                    continue;
                dot.transform.position = flight.Position(time);
                float strength = 1 - i / (float)dots.Length;
                dot.transform.localScale = Vector3.one * (.073f + .093f * strength);
                dot.color = new Color(.71f, 1f, .97f, .23f + .70f * strength);
            }

            if (airborne && !ended)
            {
                while (nextTrail <= flightTime)
                {
                    int last = Mathf.Min(trailCount, trail.Length - 1);
                    Array.Copy(trailPositions, 0, trailPositions, 1, last);
                    trailPositions[0] = flight.Position(nextTrail);
                    trailCount = Mathf.Min(trail.Length, trailCount + 1);
                    nextTrail += .017f;
                }
            }
            else
                trailCount = 0;

            for (int i = 0; i < trail.Length; i++)
            {
                SpriteRenderer particle = trail[i];
                particle.enabled = i < trailCount;
                if (!particle.enabled)
                    continue;
                float strength = 1 - i / (float)trail.Length;
                particle.transform.position = trailPositions[i];
                particle.transform.localScale = Vector3.one * (.19f + .57f * strength);
                particle.color = new Color(1, .37f + .37f * strength, .13f, strength * .78f);
            }

            landingAge += Time.deltaTime;
            landingRing.enabled = landingAge < .30f;
            if (landingRing.enabled)
            {
                landingRing.transform.localScale = Vector3.one * (.22f + landingAge * 4.5f);
                landingRing.color = new Color(.70f, 1f, .87f, 1 - landingAge / .30f);
            }
        }

        public void DrawHud(Rect board, Rect safe, float height, float speed, float air,
            bool showControls, string endReason, float best)
        {
            if (left == null)
            {
                left = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
                center = new GUIStyle(left) { alignment = TextAnchor.MiddleCenter };
                right = new GUIStyle(left) { alignment = TextAnchor.MiddleRight };
            }

            float top = Screen.height - board.yMax;
            float bottom = top + board.height;
            var letterbox = new Color(.010f, .015f, .035f);
            Fill(new Rect(0, 0, Screen.width, top), letterbox);
            Fill(new Rect(0, bottom, Screen.width, Screen.height - bottom), letterbox);
            Fill(new Rect(0, top, board.x, board.height), letterbox);
            Fill(new Rect(board.xMax, top, Screen.width - board.xMax, board.height), letterbox);
            Fill(new Rect(board.x, top, 1, board.height), new Color(.21f, .30f, .47f));
            Fill(new Rect(board.xMax - 1, top, 1, board.height), new Color(.21f, .30f, .47f));

            float size = board.width / 400;
            float leftEdge = Mathf.Clamp(safe.xMin, board.xMin, board.xMax) - board.xMin;
            float rightEdge = board.xMax - Mathf.Clamp(safe.xMax, board.xMin, board.xMax);
            float topInset = Mathf.Max(0, Screen.height - safe.yMax - top);
            float bottomInset = Mathf.Max(0, safe.yMin - board.yMin);

            Matrix4x4 matrix = GUI.matrix;
            GUI.matrix = matrix * Matrix4x4.TRS(new Vector3(board.x, top, 0), Quaternion.identity, new Vector3(size, size, 1));

            const float w = 400;
            float h = board.height / size;
            float x = 23 + leftEdge / size;
            float xRight = w - 23 - rightEdge / size;
            float y = 16 + topInset / size;
            Fill(new Rect(x, y + 12, 3, 21), Mint);
            Label(new Rect(x + 12, y, 172, 32), "ORBIT HOP", left, 22, Paper, true);
            Label(new Rect(x + 12, y + 30, 150, 18), $"{speed:0.00}× SPEED", left, 12, Muted);
            Label(new Rect(xRight - 145, y - 1, 145, 38), Meters(height), right, 28, Paper, true);
            Label(new Rect(xRight - 128, y + 30, 128, 18), "ALTITUDE", right, 12, Muted);
            Fill(new Rect(x, y + 56, xRight - x, 1), new Color(.46f, .64f, .84f, .37f));
            if (air >= 0)
                Fill(new Rect(x, y + 56, (xRight - x) * Mathf.Clamp01(air), 2), Color.Lerp(Orange, Mint, air));

            if (showControls && endReason == null)
            {
                float helpY = h - 93 - bottomInset / size;
                Fill(new Rect(68, helpY, 264, 58), new Color(.029f, .050f, .12f, .94f));
                Label(new Rect(68, helpY + 5, 264, 26), "TAP / CLICK / SPACE", center, 17, Mint, true);
                Label(new Rect(68, helpY + 30, 264, 20), "Jump along the dotted path", center, 13, Paper);
            }

            for (int i = 0; i < 27; i++)
                Fill(new Rect(6 + i * 15, h - 5, 8, 1), new Color(1, .43f, .27f, .65f));

            if (endReason != null)
                DrawResult(h, endReason, height, best);

            GUI.matrix = matrix;

        }

        private void DrawResult(float height, string reason, float score, float best)
        {
            Fill(new Rect(0, 0, 400, height), new Color(.014f, .021f, .060f, .74f));
            float y = (height - 266) / 2;
            Fill(new Rect(28, y, 344, 266), Ink);
            Fill(new Rect(28, y, 344, 2), Mint);
            Label(new Rect(42, y + 20, 316, 23), "RUN COMPLETE", center, 15, Mint, true);
            Label(new Rect(42, y + 46, 316, 69), Meters(score), center, 58, Paper, true);
            Label(new Rect(42, y + 121, 316, 23), reason, center, 15, Orange, true);
            Label(new Rect(42, y + 151, 316, 24), $"PERSONAL BEST   {Meters(best)}", center, 15, Muted);
            Fill(new Rect(54, y + 195, 292, 45), Mint);
            Label(new Rect(54, y + 195, 292, 45), "TAP / CLICK / SPACE TO RETRY", center, 15, Ink, true);
        }

        private static string Meters(float height) => $"{Mathf.FloorToInt(height)} m";

        private static void Label(Rect rect, string text, GUIStyle style, int size, Color color, bool bold = false)
        {
            style.fontSize = size;
            style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            style.normal.textColor = color;
            GUI.Label(rect, text, style);
        }

        private static void Fill(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        private SpriteRenderer MakeSprite(string name, Sprite sprite, int order)
        {
            var renderer = new GameObject(name).AddComponent<SpriteRenderer>();
            renderer.transform.SetParent(root, false);
            renderer.sprite = sprite;
            renderer.sortingOrder = order;
            return renderer;
        }

        private Sprite CreateSprite(int width, int height, Vector2 pivot, Func<float, float, Color> pixel)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = pixel(2 * (x + .5f) / width - 1, 2 * (y + .5f) / height - 1);
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            var sprite = Sprite.Create(texture, new Rect(0, 0, width, height), pivot, width, 0, SpriteMeshType.FullRect);
            assets.Add(sprite);
            assets.Add(texture);
            return sprite;
        }

        private static Color PlanetPixel(float x, float y, Color rim, Color terrain)
        {
            float radius = Mathf.Sqrt(x * x + y * y);
            float light = Mathf.Clamp01(.49f + .35f * y - .34f * x);
            Color body = Color.Lerp(Ink, terrain, .28f + .78f * light);
            float wave = y + .19f * x + .085f * Mathf.Sin(x * 5.8f + y * 2);
            body = Color.Lerp(body, rim, (Cover(Mathf.Abs(wave + .32f) - .063f, .04f) +
                Cover(Mathf.Abs(wave - .19f) - .023f, .03f)) * .15f);
            body = Color.Lerp(body, Ink, Cover(Ellipse(x, y, -.27f, .29f, .16f, .12f), .12f) * .35f);
            body = Color.Lerp(body, Ink, Cover(Ellipse(x, y, .37f, -.13f, .10f, .075f), .14f) * .38f);
            Color edge = Color.Lerp(rim, Paper, light * .52f);
            float rimLight = Cover(Mathf.Abs(radius - .771f) - .020f, .013f);
            if (radius < .78f)
                return Color.Lerp(body, edge, rimLight);
            edge.a = Mathf.Max(rimLight, Mathf.Exp(-(radius - .78f) * 19) * .42f) * Cover(radius - .99f, .04f);
            return edge;
        }

        private static Color AstronautPixel(float x, float y, float step)
        {
            Color color = Color.clear;
            Paint(ref color, new Color(.24f, .13f, .15f), Ellipse(x, y, -.42f, -.13f, .29f, .38f), .10f);
            Paint(ref color, Orange, Ellipse(x, y, -.44f, -.10f, .22f, .29f), .09f);
            Paint(ref color, new Color(.55f, .21f, .15f), Ellipse(x, y, -.20f + step * .38f, -.59f, .23f, .23f), .10f);
            Paint(ref color, Color.Lerp(Orange, Paper, .31f), Ellipse(x, y, .20f - step * .34f, -.61f, .23f, .23f), .10f);
            Paint(ref color, new Color(.26f, .17f, .21f), Ellipse(x, y, -.12f + step * .56f, -.77f, .28f, .075f), .16f);
            Paint(ref color, Paper, Ellipse(x, y, .28f - step * .53f, -.77f, .25f, .075f), .16f);
            Paint(ref color, new Color(.69f, .26f, .16f), Ellipse(x, y, .02f, -.31f, .46f, .28f), .09f);
            Paint(ref color, Orange, Ellipse(x, y, .04f, -.24f, .39f, .25f), .09f);
            Paint(ref color, new Color(.30f, .17f, .23f), Ellipse(x, y, .54f + step * .28f, -.33f, .19f, .15f), .10f);
            Paint(ref color, new Color(1f, .75f, .41f), Ellipse(x, y, .43f + step * .29f, -.25f, .28f, .12f), .10f);
            Paint(ref color, new Color(.43f, .18f, .15f), Ellipse(x, y, .02f, .29f, .66f, .52f), .045f);
            Paint(ref color, Orange, Ellipse(x, y, .02f, .32f, .60f, .47f), .05f);
            Paint(ref color, new Color(1f, .79f, .48f), Ellipse(x, y, .11f, .36f, .52f, .38f), .06f);
            Paint(ref color, new Color(.075f, .13f, .26f), Ellipse(x, y, .24f, .32f, .47f, .29f), .06f);
            Paint(ref color, new Color(.25f, .57f, .70f), Ellipse(x, y, .34f, .36f, .35f, .20f), .08f);
            Paint(ref color, new Color(.75f, 1f, 1f), Ellipse(x, y, .42f, .44f, .20f, .039f), .24f);
            Paint(ref color, Ink, Ellipse(x, y, -.45f, .27f, .13f, .13f), .10f);
            Paint(ref color, Paper, Ellipse(x, y, -.45f, .27f, .076f, .075f), .13f);
            return color;
        }

        private static float Ellipse(float x, float y, float cx, float cy, float rx, float ry) =>
            new Vector2((x - cx) / rx, (y - cy) / ry).magnitude - 1;

        private static float Cover(float distance, float edge) => Mathf.Clamp01(.5f - distance / edge);

        private static void Paint(ref Color canvas, Color color, float distance, float edge)
        {
            float opacity = Cover(distance, edge);
            if (opacity <= 0)
                return;
            float alpha = opacity + canvas.a * (1 - opacity);
            canvas = Color.Lerp(canvas, color, opacity / alpha);
            canvas.a = alpha;
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(root.gameObject);
            foreach (var asset in assets)
                UnityEngine.Object.Destroy(asset);
        }
    }
}
