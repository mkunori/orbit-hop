using UnityEngine;
using UnityEngine.InputSystem;

namespace OrbitHop
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class OrbitHopGame : MonoBehaviour
    {
        private const string BestKey = "OrbitHop.BestHeight";
        private const float BoardAspect = 9f / 16;
        private const int GuidedJumps = 5;
        private const float BestFlashSeconds = 1.25f;
        private const float Turn = 2 * Mathf.PI;

        [Header("World (1 unit = 1 m)")]
        [SerializeField, Min(9)] private float viewWidth = 9;
        [SerializeField] private int courseSeed = 0;
        [SerializeField, Min(.1f)] private float cameraFollowOffset = 1.65f;

        [Header("Movement at 1x")]
        [SerializeField, Min(.1f)] private float orbitPeriod = 3.2f;
        [SerializeField, Min(.1f)] private float jumpSpeed = 9;
        [SerializeField, Min(.1f)] private float gravity = 10;
        [SerializeField, Min(.1f)] private float airLimit = 2;

        [Header("Planet attraction while airborne")]
        [SerializeField, Min(0)] private float attractionRange = .9f;
        [SerializeField, Min(0)] private float attractionStrength = 2.5f;

        [Header("Star gates")]
        [SerializeField] private bool enableStarGates = false;
        [SerializeField, Min(0)] private float gateRadius = .27f;
        [SerializeField, Min(0)] private float gatePickupRadius = .42f;
        [SerializeField, Min(1)] private int gateSectionInterval = 3;

        [Header("Interface")]
        [SerializeField] private Font hudFont = null;

        [System.Serializable]
        private struct SpeedStage
        {
            [Min(0)] public float height;
            [Min(1)] public float multiplier;

            public SpeedStage(float height, float multiplier)
            {
                this.height = height;
                this.multiplier = multiplier;
            }
        }

        [Header("Height (m) / speed multiplier")]
        [SerializeField] private SpeedStage[] speedStages =
        {
            new(0, 1), new(5, 1.10f), new(12, 1.20f), new(20, 1.30f),
            new(30, 1.45f), new(45, 1.60f), new(65, 1.75f)
        };

        private Camera gameplayCamera;
        private OrbitView view;
        private Course course;
        private Planet planet;
        private FlightPhysics physics;
        private readonly FlightPath flight = new();
        private readonly FlightPath guide = new();
        private Planet destination;
        private string endReason;
        private double flightTime;
        private double flightEnd;
        private float angle;
        private int direction;
        private int jumpsLaunched;
        private float speed;
        private Vector2 position;
        private Vector2 astronautUp;
        private float initialHeight;
        private float highest;
        private float cameraY;
        private float best;
        private float previousBest;
        private float bestFlashUntil;
        private bool hadBest;
        private bool showBestLine;
        private bool beatDisplayedBest;
        private int activeSeed;
        private int stars;
        private bool airborne;
        private bool endsAtFallLine;
        private bool showControls;
        private float recentTouchUntil;
        private Vector2 recentTouchPosition;
        private Rect boardPixels;
        private int lastWidth;
        private int lastHeight;

        private float HalfHeight => viewWidth / BoardAspect / 2;
        private FlightCamera CurrentFlightCamera => new(cameraY, cameraFollowOffset, HalfHeight);

        private void Awake()
        {
            gameplayCamera = GetComponent<Camera>();
            gameplayCamera.orthographic = true;
            gameplayCamera.backgroundColor = new Color(.015f, .023f, .058f);
            view = new OrbitView(transform, viewWidth, HalfHeight, hudFont);
            best = PlayerPrefs.GetFloat(BestKey);
            hadBest = PlayerPrefs.HasKey(BestKey);
            Resize();
            ResetRun(courseSeed == 0 ? NewSeed() : courseSeed);
        }

        private int NewSeed()
        {
            // System.Random gives positive and negative seeds of the same magnitude the same layout.
            int previousMagnitude = activeSeed == int.MinValue ? int.MaxValue : System.Math.Abs(activeSeed);
            int seed;
            do
                seed = System.Guid.NewGuid().GetHashCode() & int.MaxValue;
            while (seed == 0 || seed == previousMagnitude);
            return seed;
        }

        private void ResetRun(int seed)
        {
            if (course != null)
            {
                foreach (Planet oldPlanet in course.Planets)
                    Destroy(oldPlanet.View);
                foreach (StarGate gate in course.Gates)
                    if (gate.View != null)
                        Destroy(gate.View.gameObject);
            }

            activeSeed = seed;
            stars = 0;
            previousBest = best;
            showBestLine = hadBest;
            beatDisplayedBest = false;
            bestFlashUntil = 0;
            physics = new FlightPhysics(jumpSpeed, gravity, attractionRange, attractionStrength);
            course = new Course(seed, viewWidth, physics, airLimit, cameraFollowOffset, HalfHeight,
                enableStarGates ? gateRadius : 0, gatePickupRadius, gateSectionInterval);
            planet = course.Planets[0];
            angle = -60 * Mathf.Deg2Rad;
            direction = 1;
            speed = SpeedAtHeight(0);
            jumpsLaunched = 0;
            airborne = false;
            flightTime = flightEnd = 0;
            destination = null;
            endReason = null;
            showControls = true;
            cameraY = HalfHeight - 4.5f;
            SetOrbitPose();
            highest = initialHeight = position.y;
            view.ResetEffects();
            UpdateView();
        }

        private void Resize()
        {
            lastWidth = Screen.width;
            lastHeight = Screen.height;
            float aspect = lastWidth / (float)Mathf.Max(1, lastHeight);
            // Render URP 2D to the full target and mask the unused edges in the HUD.
            // The board retains exactly the same world bounds at every resolution.
            if (aspect > BoardAspect)
            {
                float width = lastHeight * BoardAspect;
                boardPixels = new Rect((lastWidth - width) / 2, 0, width, lastHeight);
            }
            else
            {
                float height = lastWidth / BoardAspect;
                boardPixels = new Rect(0, (lastHeight - height) / 2, lastWidth, height);
            }
            gameplayCamera.aspect = aspect;
            gameplayCamera.orthographicSize = HalfHeight * lastHeight / boardPixels.height;
        }

        private void Update()
        {
            if (lastWidth != Screen.width || lastHeight != Screen.height)
                Resize();

            var (space, pointer) = ReadPress();
            if (endReason != null)
            {
                // Repaint only draws the buttons. This is the sole consumer of press edges.
                if (space)
                    ResetRun(activeSeed);
                else if (pointer.HasValue)
                {
                    RetryChoice choice = OrbitView.ResultChoiceAt(boardPixels, Screen.safeArea, pointer.Value, course.StarsEnabled);
                    if (choice != RetryChoice.None)
                        ResetRun(choice == RetryChoice.SameCourse ? activeSeed : NewSeed());
                }
                return;
            }

            if ((space || pointer.HasValue) && !airborne)
                Launch();

            double remaining = Time.deltaTime;
            if (airborne)
                remaining = AdvanceFlight(remaining);
            if (!airborne && endReason == null)
                AdvanceOrbit(remaining);
            UpdateView();
        }

        private (bool space, Vector2? pointer) ReadPress()
        {
            var touch = Touchscreen.current?.primaryTouch;
            bool touchPressed = touch != null && touch.press.wasPressedThisFrame;
            if (touch != null && (touchPressed || touch.press.isPressed || touch.press.wasReleasedThisFrame))
            {
                recentTouchUntil = Time.unscaledTime + .45f;
                recentTouchPosition = touch.position.ReadValue();
            }

            var mouse = Mouse.current;
            bool mousePressed = mouse != null && mouse.leftButton.wasPressedThisFrame;
            if (mousePressed && Time.unscaledTime < recentTouchUntil &&
                (mouse.position.ReadValue() - recentTouchPosition).sqrMagnitude < 48 * 48)
                mousePressed = false;

            Vector2? pointer = touchPressed ? recentTouchPosition : mousePressed ? mouse.position.ReadValue() : null;
            return (Keyboard.current?.spaceKey.wasPressedThisFrame ?? false, pointer);
        }

        private void Launch()
        {
            FlightResult result = physics.Trace(planet, angle, direction, course.Planets, airLimit, flight, CurrentFlightCamera);
            flightTime = 0;
            airborne = true;
            destination = result.Landing;
            endsAtFallLine = result.Fell;
            flightEnd = result.Time;
            jumpsLaunched++;
            view.BeginTrail(position);
        }

        private double AdvanceFlight(double realTime)
        {
            double frameEnd = flightTime + realTime * speed;
            double next = System.Math.Min(frameEnd, flightEnd);
            foreach (StarGate gate in course.Gates)
                if (!gate.Collected && flight.Crosses(gate.Center, gate.PickupRadius, flightTime, next))
                    CollectGate(gate);

            RecordPeak(flight.Peak(next));
            flightTime = next;
            position = flight.Position(next);
            if (frameEnd < flightEnd)
                return 0;

            if (destination == null)
            {
                EndRun(endsAtFallLine ? "画面下に落下" : "空中時間切れ");
                return 0;
            }

            double remainder = (frameEnd - flightEnd) / speed;
            if (destination != planet)
                showControls = false;
            planet = destination;
            Vector2 normal = (position - planet.Center).normalized;
            angle = Mathf.Atan2(normal.y, normal.x);
            float tangentSpeed = Vector2.Dot(flight.Velocity(next), new Vector2(-normal.y, normal.x));
            if (Mathf.Abs(tangentSpeed) > .01f)
                direction = tangentSpeed > 0 ? 1 : -1;
            // A head-on arrival keeps the previous direction.
            airborne = false;
            speed = Mathf.Max(speed, SpeedAtHeight(highest - initialHeight));
            SetOrbitPose();
            view.Land(position);
            return remainder;
        }

        private void CollectGate(StarGate gate)
        {
            gate.Collected = true;
            gate.CollectedFlashUntil = Time.unscaledTime + OrbitView.GateFlashSeconds;
            stars++;
        }

        private void AdvanceOrbit(double realTime)
        {
            float travel = (float)(realTime * speed * (Turn / orbitPeriod));
            float distanceToTop = Mathf.Repeat((Mathf.PI / 2 - angle) * direction, Turn);
            if (distanceToTop <= travel)
                RecordPeak(planet.Center.y + planet.Radius);
            float startAngle = angle;
            Vector2 startPosition = position;
            float sweep = direction * travel;
            angle = Mathf.Repeat(startAngle + sweep, Turn);
            SetOrbitPose();

            foreach (StarGate gate in course.Gates)
                if (!gate.Collected && OrbitArc.Touches(planet, startAngle, sweep, startPosition, position, gate))
                    CollectGate(gate);
            RecordPeak(position.y);
        }

        private void SetOrbitPose()
        {
            astronautUp = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            position = planet.Center + astronautUp * planet.Radius;
        }

        private void RecordPeak(float peak)
        {
            highest = Mathf.Max(highest, peak);
            cameraY = Mathf.Max(cameraY, peak - cameraFollowOffset);
            if (showBestLine && !beatDisplayedBest &&
                Mathf.FloorToInt(highest - initialHeight) > Mathf.FloorToInt(previousBest))
            {
                beatDisplayedBest = true;
                bestFlashUntil = Time.unscaledTime + BestFlashSeconds;
            }
        }

        private float SpeedAtHeight(float height)
        {
            float multiplier = 1;
            foreach (SpeedStage stage in speedStages)
                if (height >= stage.height)
                    multiplier = Mathf.Max(multiplier, stage.multiplier);
            return multiplier;
        }

        private void EndRun(string reason)
        {
            endReason = reason;
            if (highest - initialHeight > best)
            {
                best = highest - initialHeight;
                hadBest = true;
                PlayerPrefs.SetFloat(BestKey, best);
                PlayerPrefs.Save();
            }
        }

        private void UpdateView()
        {
            transform.position = new Vector3(0, cameraY, -10);
            // Freeze the collider list during flight so the resolved impact remains authoritative.
            if (!airborne)
            {
                course.Prune(cameraY - HalfHeight, planet);
                course.Extend(cameraY + HalfHeight, planet);
            }
            foreach (Planet item in course.Planets)
                if (item.View == null)
                    item.View = view.CreatePlanet(item);

            foreach (StarGate gate in course.Gates)
                view.DrawGate(gate);

            bool showGuide = !airborne && endReason == null && jumpsLaunched < GuidedJumps;
            if (showGuide)
                physics.Trace(planet, angle, direction, course.Planets,
                    System.Math.Min(airLimit, OrbitView.GuideDuration), guide, CurrentFlightCamera);
            Vector2 up = astronautUp;
            if (airborne)
            {
                Vector2 along = flight.Velocity(flightTime).normalized;
                if (along != Vector2.zero)
                    up = new Vector2(-along.y, along.x) * -direction;
            }
            view.DrawWorld(cameraY, position, up, direction, speed, airborne, endReason != null, showGuide, showGuide ? guide : flight, flightTime);
        }

        private void OnDestroy() => view?.Dispose();

        private void OnGUI()
        {
            if (view == null || Event.current.type != EventType.Repaint)
                return;
            float? bestLine = showBestLine ? (cameraY + HalfHeight - (initialHeight + previousBest)) / (2 * HalfHeight) : null;
            float bestFlash = Mathf.Clamp01((bestFlashUntil - Time.unscaledTime) / BestFlashSeconds);
            view.DrawHud(boardPixels, Screen.safeArea, highest - initialHeight, speed, course.StarsEnabled ? stars : null,
                airborne && endReason == null ? 1 - (float)(flightTime / airLimit) : -1,
                showControls && jumpsLaunched < GuidedJumps, endReason, best, bestLine, previousBest, bestFlash);
        }
    }
}
