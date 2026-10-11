using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Game.Realm;
using HarmonyLib;
using Rewired;
using UnityEngine;

[DefaultExecutionOrder(30000)]
[BepInPlugin("local.bloodwest.blink", "Blood West Blink", "0.1.8")]
public sealed class Blink : BaseUnityPlugin
{
    ConfigEntry<KeyCode> key;
    ConfigEntry<float> range, cooldown;
    ConfigEntry<bool> diagnostics;
    ConfigEntry<bool> handAnimation;
    BlinkHand hand;
    BlinkAudio sound;
    ConfigEntry<float> soundVolume;
    bool pending;
    float pendingAt, travelAt = -100;
    Vector3 pendingTarget;
    RaycastHit chosenFloor, pendingFloor;
    PlayerCharacter zonePlayer;
    int zoneChecks;
    string pathBlocker;
    Camera pulseCamera;
    float baseFov;
    Texture2D[] smoke;
    PlayerCharacter player;
    bool aiming, valid;
    Vector3 target;
    float readyAt, flashUntil, searchAt;
    Vector3 markerGround, markerNormal;
    bool wasHeld;
    string status = "Starting", lastStatus;
    string feedback = "";
    float feedbackUntil;
    int lastTickFrame = -1;
    Harmony harmony;
    static Blink instance;
    static readonly PropertyInfo jumpSpeed = typeof(PlayerCharacter).GetProperty("JumpSpeed");
    static readonly PropertyInfo gravitySpeed = typeof(PlayerCharacter).GetProperty("GravitySpeed");

    void Awake()
    {
        key = Config.Bind("Blink", "Key", KeyCode.V, "Hold to aim; release to blink. Right mouse cancels.");
        range = Config.Bind("Blink", "Range", 15f, new ConfigDescription("Maximum distance in metres.", new AcceptableValueRange<float>(2, 40)));
        cooldown = Config.Bind("Blink", "Cooldown", 2f, new ConfigDescription("Cooldown in seconds.", new AcceptableValueRange<float>(0, 30)));
        diagnostics = Config.Bind("Visuals", "Diagnostics", false, "Show technical status and targeting reasons.");
        handAnimation = Config.Bind("Visuals", "LeftHandAnimation", true, "Animate the existing left hand while aiming and casting Blink.");
        hand = new BlinkHand(Logger);
        soundVolume = Config.Bind("Audio", "Volume", 0.55f, new ConfigDescription("Blink effect volume.", new AcceptableValueRange<float>(0, 1)));
        sound = new BlinkAudio(Logger);
        instance = this;
        harmony = new Harmony("local.bloodwest.blink");
        harmony.Patch(AccessTools.Method(typeof(PlayerCharacter), "Update"),
            prefix: new HarmonyMethod(typeof(Blink), nameof(BeforePlayerUpdated)),
            postfix: new HarmonyMethod(typeof(Blink), nameof(PlayerUpdated)));
        Logger.LogInfo("Blink 0.1.8 loaded; left-hand casting gesture enabled. Hold V or F6; release to blink.");
    }

    static void BeforePlayerUpdated()
    {
        if (instance) { instance.hand?.Restore(); instance.RestoreCamera(); }
    }

    void RestoreCamera()
    {
        if (pulseCamera) { pulseCamera.fieldOfView = baseFov; pulseCamera = null; }
    }
    void Update() { hand?.Restore(); RestoreCamera(); }

    void FixedUpdate()
    {
        if (player && (zonePlayer != player || zoneChecks > 0))
        {
            ReconcileSafeZone(); zonePlayer = player;
            if (zoneChecks > 0) zoneChecks--;
        }
    }

    void ReconcileSafeZone()
    {
        var cc = player.FieldCharacterController;
        if (!cc || !cc.enabled) return;
        Vector3 center = player.transform.TransformPoint(cc.center);
        float half = Mathf.Max(0, cc.height * 0.5f - cc.radius);
        bool inside = false;
        foreach (var collider in Physics.OverlapCapsule(center - Vector3.up * half, center + Vector3.up * half,
            cc.radius, ~0, QueryTriggerInteraction.Collide))
        {
            if (!collider.isTrigger || Own(collider)) continue;
            var zone = collider.GetComponentInParent<SafeZoneTrigger>();
            if (zone && zone.isActiveAndEnabled) { inside = true; break; }
        }
        if (player.IsInSafeZone != inside)
        {
            Logger.LogInfo("Safe zone corrected after Blink/spawn: " + player.IsInSafeZone + " -> " + inside);
            player.IsInSafeZone = inside;
        }
    }

    static void PlayerUpdated(PlayerCharacter __instance)
    {
        if (!instance || !__instance || !__instance.IsProcessingInput) return;
        instance.player = __instance;
        instance.Tick();
    }

    string BlockReason()
    {
        if (!player) return "Waiting for player";
        if (!player.gameObject.activeInHierarchy) return "Player inactive";
        if (player.isDead) return "Player dead";
        if (Time.timeScale <= 0 || !player.IsProcessingInput) return "Menu / input paused";
        if (player.IsSleeping) return "Sleeping";
        if (player.Dialog != null) return "Dialogue";
        if (player.IsClimbingLadder) return "On ladder";
        if (player.PreventDeathUntilNextTeleport) return "Game teleport pending";
        if (!player.FieldCharacterController || !player.FieldCharacterController.enabled) return "Controller unavailable";
        if (!player.MainCamera) return "Camera unavailable";
        return "Ready";
    }

    bool CanBlink()
    {
        return BlockReason() == "Ready";
    }

    void LateUpdate()
    {
        if (!player && Time.unscaledTime >= searchAt)
        {
            searchAt = Time.unscaledTime + 1;
            player = FindObjectOfType<PlayerCharacter>();
        }
        Tick();
        hand?.Render(player, aiming, handAnimation.Value && CanBlink());
        sound?.Update((aiming || pending) && CanBlink(), soundVolume.Value);
        if (CanBlink() && Time.unscaledTime - travelAt < 0.28f)
        {
            pulseCamera = player.MainCamera;
            baseFov = pulseCamera.fieldOfView;
            pulseCamera.fieldOfView = baseFov + 9 * Mathf.Sin((Time.unscaledTime - travelAt) / 0.28f * Mathf.PI);
        }
    }

    bool Held(KeyCode code)
    {
        return Input.GetKey(code) || (ReInput.isReady && ReInput.controllers.Keyboard.GetKey(code));
    }

    void Tick()
    {
        if (lastTickFrame == Time.frameCount) return;
        lastTickFrame = Time.frameCount;
        status = BlockReason();
        if (status != lastStatus)
        {
            Logger.LogInfo("State: " + status + (player ? " | player=" + player.name : ""));
            lastStatus = status;
        }
        bool held = Held(key.Value) || Held(KeyCode.F6);
        bool down = held && !wasHeld;
        bool up = !held && wasHeld;
        wasHeld = held;
        if (down) Logger.LogInfo("Blink key received; " + status);
        if (!CanBlink()) { Cancel(); return; }
        if (pending)
        {
            if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape)) { Cancel(); return; }
            if (Time.time < pendingAt) return;
            pending = false;
            // Keep the released target fixed while sprinting/turning during the casting gesture.
            RaycastHit support;
            if (pendingFloor.collider && Ray(pendingFloor.point + Vector3.up * 0.25f, Vector3.down, 0.55f, out support)
                && Vector3.Distance(support.point, pendingFloor.point) < 0.3f && ValidateLanding(support, out target)) Teleport();
            else
            {
                Logger.LogInfo("Blink cast cancelled at fixed target " + pendingTarget + ": " + feedback);
                sound?.Reject(soundVolume.Value);
            }
            return;
        }
        if (down) aiming = true;
        if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape)) { Cancel(); return; }
        if (!aiming) return;
        valid = FindTarget(out target);
        if (Time.time < readyAt) { valid = false; feedback = "Blink recharging"; }
        if (up)
        {
            if (valid && Time.time >= readyAt)
            {
                pending = true; pendingAt = Time.time + 0.12f; pendingTarget = target; pendingFloor = chosenFloor;
                hand?.Cast(); aiming = false;
            }
            else
            {
                feedbackUntil = Time.unscaledTime + 3; Logger.LogInfo("Blink rejected: " + feedback);
                sound?.Reject(soundVolume.Value); Cancel();
            }
        }
        else if (!held) Cancel();
    }

    bool Own(Collider collider) { return collider.transform.IsChildOf(player.transform); }
    bool Ray(Vector3 origin, Vector3 direction, float distance, out RaycastHit nearest)
    {
        nearest = default(RaycastHit);
        float best = float.PositiveInfinity;
        foreach (var hit in Physics.RaycastAll(origin, direction, distance, player.CollisionMask, QueryTriggerInteraction.Ignore))
            if (!Own(hit.collider) && hit.distance < best) { nearest = hit; best = hit.distance; }
        return best < float.PositiveInfinity;
    }

    bool FindTarget(out Vector3 position)
    {
        var camera = player.MainCamera.transform;
        var cc = player.FieldCharacterController;
        float slopeLimit = Mathf.Min(cc.slopeLimit, 50);
        RaycastHit aim;
        bool hitAim = Ray(camera.position, camera.forward, range.Value + cc.height, out aim);
        Vector3 sample = hitAim ? aim.point : camera.position + camera.forward * Mathf.Max(1, range.Value - 1);
        markerGround = sample;
        markerNormal = hitAim ? aim.normal : Vector3.up;
        position = sample;

        // A directly aimed walkable surface is exact: don't offset it sideways or search past it.
        if (hitAim && Vector3.Angle(aim.normal, Vector3.up) <= slopeLimit)
        {
            if (ValidateLanding(aim, out position)) return true;
            string directFailure = feedback;
            // At an upper lip the crosshair may land too close to the edge for the full capsule.
            if (aim.point.y > player.transform.position.y + 0.3f)
            {
                Vector3 inward = Vector3.ProjectOnPlane(camera.forward, Vector3.up).normalized;
                for (int inset = 1; inset <= 3; inset++)
                {
                    RaycastHit top;
                    if (Ray(aim.point + inward * (inset * 0.35f) + Vector3.up * 0.5f, Vector3.down, 0.9f, out top)
                        && ValidateLanding(top, out position)) return true;
                }
            }
            markerGround = aim.point; markerNormal = aim.normal;
            return Reject(directFailure);
        }

        // When aiming at a lip, look just behind it for a top surface up to 2.8 m above the hit.
        // The complete capsule route is still checked, so a wall or ceiling cannot be bypassed.
        if (hitAim && aim.normal.y < Mathf.Cos(slopeLimit * Mathf.Deg2Rad) && aim.normal.y > -0.7f)
        {
            Vector3 inward = Vector3.ProjectOnPlane(-aim.normal, Vector3.up).normalized;
            bool foundTop = false;
            Vector3 failedGround = markerGround, failedNormal = markerNormal;
            string failedReason = "No ledge top";
            for (int step = 1; step <= 8; step++)
            {
                for (int depth = 0; depth < 3; depth++)
                {
                    Vector3 probe = aim.point + inward * (cc.radius + 0.20f + depth * 0.5f) + Vector3.up * (step * 0.5f);
                    RaycastHit top;
                    if (!Ray(probe, Vector3.down, step * 0.5f + 0.15f, out top)
                        || top.point.y < aim.point.y - 0.05f || Vector3.Angle(top.normal, Vector3.up) > slopeLimit) continue;
                    if (ValidateLanding(top, out position)) return true;
                    if (!foundTop) { failedGround = markerGround; failedNormal = markerNormal; failedReason = feedback; }
                    foundTop = true;
                }
            }
            if (foundTop) { markerGround = failedGround; markerNormal = failedNormal; return Reject("Ledge: " + failedReason); }
        }

        // No visible floor: look down from the end of the aim ray, limited by the actual range.
        Vector3 dropOrigin = hitAim ? aim.point + aim.normal * (cc.radius + 0.12f) : sample;
        RaycastHit floor;
        if (Ray(dropOrigin + Vector3.up * 0.15f, Vector3.down, range.Value + cc.height, out floor))
            return ValidateLanding(floor, out position);
        markerGround = sample;
        markerNormal = hitAim ? aim.normal : Vector3.up;
        return Reject("No reachable surface");
    }

    bool ValidateLanding(RaycastHit floor, out Vector3 position)
    {
        chosenFloor = floor;
        var cc = player.FieldCharacterController;
        markerGround = floor.point;
        markerNormal = floor.normal;
        position = floor.point;
        float slope = Vector3.Angle(floor.normal, Vector3.up);
        if (slope > Mathf.Min(cc.slopeLimit, 50)) return Reject("Surface too steep");
        // Lift the capsule enough that the side of its lower hemisphere clears sloped terrain.
        float slopeClearance = cc.radius * (1f / Mathf.Max(0.1f, floor.normal.y) - 1f);
        float bottomOffset = cc.center.y - cc.height * 0.5f;
        position += Vector3.up * (0.075f + slopeClearance - bottomOffset);
        float distance = Vector3.Distance(player.transform.position, position);
        if (distance > range.Value) return Reject("Too far: aim closer");
        if (distance < 0.7f) return Reject("Too close");
        Vector3 center = position + player.transform.rotation * cc.center;
        float half = Mathf.Max(0, cc.height * 0.5f - cc.radius);
        foreach (var collider in Physics.OverlapCapsule(center - Vector3.up * half, center + Vector3.up * half,
            cc.radius, player.CollisionMask, QueryTriggerInteraction.Ignore))
            if (!Own(collider)) return Reject("Landing blocked: " + collider.name);

        Vector3 start = player.transform.position;
        if (ClearBodySegment(start, position)) { feedback = "Safe destination"; return true; }
        // Blink over a ledge instead of requiring a diagonal body sweep through its face.
        // Ascents rise first; descents cross the edge first. Both use a fully clear raised route.
        for (int lift = 0; lift < 4; lift++)
        {
            float travelHeight = Mathf.Max(start.y, position.y) + 0.25f + lift * 0.65f;
            Vector3 raisedStart = new Vector3(start.x, travelHeight, start.z);
            Vector3 raisedEnd = new Vector3(position.x, travelHeight, position.z);
            if (ClearBodySegment(start, raisedStart) && ClearBodySegment(raisedStart, raisedEnd)
                && ClearBodySegment(raisedEnd, position))
            { feedback = "Safe ledge destination"; return true; }
        }
        return Reject("Path blocked: " + pathBlocker);
    }

    bool ClearBodySegment(Vector3 start, Vector3 end)
    {
        var cc = player.FieldCharacterController;
        Vector3 delta = end - start;
        if (delta.sqrMagnitude < 0.000001f) return true;
        Vector3 center = start + player.transform.rotation * cc.center;
        float half = Mathf.Max(0, cc.height * 0.5f - cc.radius);
        float radius = Mathf.Max(0.05f, cc.radius - 0.035f);
        foreach (var hit in Physics.CapsuleCastAll(center - Vector3.up * half, center + Vector3.up * half,
            radius, delta.normalized, delta.magnitude, player.CollisionMask, QueryTriggerInteraction.Ignore))
            if (!Own(hit.collider))
            {
                // CharacterController can rest slightly inside terrain within its skin width.
                // Ignore only an immediate walkable support contact while moving away from it.
                if (hit.distance <= cc.skinWidth + 0.01f && hit.normal.y > 0.65f
                    && Vector3.Dot(delta.normalized, hit.normal) >= -0.01f) continue;
                pathBlocker = hit.collider.name + " (distance " + hit.distance.ToString("0.00") + ")";
                return false;
            }
        return true;
    }

    bool Reject(string reason) { feedback = reason; return false; }

    void Teleport()
    {
        var cc = player.FieldCharacterController;
        cc.enabled = false;
        try
        {
            player.transform.position = target;
            player.FallingStartHeight = target.y;
            player.GravSpeed = 0;
            player.IsJumping = false;
            player.IsJumpingRightNow = false;
            player.Status = PlayerCharacter.GroundStatus.Falling;
            player.SetSpeedAdditional(Vector3.zero);
            jumpSpeed.SetValue(player, Vector3.zero, null);
            gravitySpeed.SetValue(player, Vector3.zero, null);
            Physics.SyncTransforms();
            readyAt = Time.time + cooldown.Value;
            flashUntil = Time.unscaledTime + 0.15f;
            travelAt = Time.unscaledTime;
            sound?.Travel(soundVolume.Value);
            Logger.LogInfo("Blinked to " + target);
        }
        catch (Exception ex) { Logger.LogError(ex); }
        finally
        {
            cc.enabled = true;
            Physics.SyncTransforms();
            ReconcileSafeZone();
            zoneChecks = 4;
        }
    }

    // Procedural soft smoke sprites are generated once, without external assets.
    void EnsureSmoke()
    {
        if (smoke != null) return;
        smoke = new Texture2D[3];
        const int size = 96;
        for (int k = 0; k < smoke.Length; k++)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "Blink mist " + k;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
                    float dx = (u - 0.5f) * 2, dy = (v - 0.5f) * 2;
                    float edge = Mathf.Clamp01(1 - dx * dx - dy * dy);
                    float coarse = Mathf.PerlinNoise(u * 4.3f + k * 13.7f, v * 4.3f + 7.1f);
                    float fine = Mathf.PerlinNoise(u * 11 + 9.3f, v * 11 + k * 8.9f);
                    float density = Mathf.Clamp01((coarse * 0.75f + fine * 0.25f - 0.24f) * 1.7f);
                    pixels[y * size + x] = new Color(1, 1, 1, edge * edge * density);
                }
            texture.SetPixels(pixels);
            texture.Apply(false, true);
            smoke[k] = texture;
        }
    }

    void DrawMarker()
    {
        if ((!aiming && !pending) || Event.current.type != EventType.Repaint) return;
        EnsureSmoke();
        var camera = player.MainCamera;
        float time = Time.unscaledTime;
        Vector3 origin = markerGround + markerNormal * 0.13f;
        Vector3 tangent = Vector3.Cross(markerNormal, Vector3.forward).normalized;
        if (tangent.sqrMagnitude < 0.01f) tangent = Vector3.right;
        Vector3 side = Vector3.Cross(markerNormal, tangent).normalized;
        // Two irregular counter-rotating streams form a low, rising vortex.
        for (int i = 0; i < 36; i++)
        {
            float seed = i * 2.399963f;
            float life = Mathf.Repeat(time * (0.22f + (i % 4) * 0.025f) + i * 0.618034f, 1);
            float fade = Mathf.Sin(life * Mathf.PI);
            float direction = i % 3 == 0 ? -1 : 1;
            float angle = seed + time * direction * (0.7f + (i % 5) * 0.09f) + life * 1.7f;
            float radius = (0.20f + (i % 5) * 0.045f) * (1 - life * 0.45f);
            Vector3 position = origin + (tangent * Mathf.Cos(angle) + side * Mathf.Sin(angle)) * radius
                + markerNormal * (life * 0.75f);
            Color tint = i % 3 == 0 ? new Color(0.20f, 0.40f, 0.65f, 0.38f * fade)
                : new Color(0.42f, 0.69f, 0.91f, 0.48f * fade);
            if (!valid) tint = new Color(0.95f, 0.12f + (i % 3) * 0.035f, 0.10f, 0.55f * fade);
            Puff(camera, position, (0.34f + life * 0.30f), angle * Mathf.Rad2Deg,
                tint, smoke[i % smoke.Length]);
        }
    }

    void Puff(Camera camera, Vector3 world, float size, float rotation, Color tint, Texture2D texture)
    {
        Vector3 screen = camera.WorldToScreenPoint(world);
        if (screen.z <= camera.nearClipPlane) return;
        Vector3 edge = camera.WorldToScreenPoint(world + camera.transform.right * size);
        float pixels = Mathf.Abs(edge.x - screen.x);
        if (pixels < 1 || pixels > Screen.height * 2) return;
        Vector2 center = new Vector2(screen.x, Screen.height - screen.y);
        var oldMatrix = GUI.matrix;
        var oldColor = GUI.color;
        GUIUtility.RotateAroundPivot(rotation, center);
        GUI.color = tint;
        GUI.DrawTexture(new Rect(center.x - pixels / 2, center.y - pixels * 0.65f, pixels, pixels * 1.3f), texture);
        GUI.matrix = oldMatrix;
        GUI.color = oldColor;
    }

    void DrawHandGlow()
    {
        if (Event.current.type != EventType.Repaint || hand == null || !hand.Wrist || hand.Glow <= 0) return;
        EnsureSmoke();
        var camera = player.FieldHandCamera;
        if (!camera) return;
        float time = Time.unscaledTime;
        for (int i = 0; i < 14; i++)
        {
            float angle = time * (i % 2 == 0 ? 2.4f : -1.8f) + i * 2.4f;
            Vector3 point = hand.Wrist.position + camera.transform.up * 0.025f + camera.transform.forward * 0.04f
                + camera.transform.right * Mathf.Cos(angle) * 0.055f + camera.transform.up * Mathf.Sin(angle) * 0.06f;
            Puff(camera, point, 0.14f, angle * Mathf.Rad2Deg,
                new Color(0.25f, 0.60f, 1f, hand.Glow * 0.5f), smoke[i % 3]);
        }
    }

    void Cancel() { aiming = false; valid = false; pending = false; }
    void OnDisable() { Cancel(); hand?.Reset(); sound?.Stop(); RestoreCamera(); }
    void OnDestroy()
    {
        harmony?.UnpatchSelf();
        hand?.Reset();
        sound?.Destroy(); RestoreCamera();
        if (instance == this) instance = null;
        if (smoke != null) foreach (var texture in smoke) if (texture) Destroy(texture);
    }
    void OnGUI()
    {
        GUI.depth = -10000;
        GUI.color = Color.white;
        if (diagnostics.Value) GUI.Box(new Rect(12, 12, 370, 28), "BLINK 0.1.8 | " + status + " | V / F6");
        if (diagnostics.Value && Time.unscaledTime < feedbackUntil)
            GUI.Box(new Rect(Screen.width / 2 - 250, Screen.height / 2 + 100, 500, 30), feedback);
        if (!CanBlink()) return;
        DrawMarker();
        DrawHandGlow();
        if (Time.unscaledTime < flashUntil)
        {
            GUI.color = new Color(0.3f, 0.55f, 0.8f, (flashUntil - Time.unscaledTime) * 0.55f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = Color.white;
        }
        if (!diagnostics.Value || (!aiming && Time.time >= readyAt)) return;
        string text = aiming ? (valid ? "BLINK: release key | RMB: cancel" : "BLINK: " + feedback)
            : "BLINK: " + (readyAt - Time.time).ToString("0.0") + "s";
        GUI.Box(new Rect(Screen.width / 2 - 210, Screen.height / 2 + 60, 420, 30), text);
    }
}
