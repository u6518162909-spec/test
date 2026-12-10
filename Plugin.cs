using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using UnityEngine;

namespace MinModMenu
{
    [BepInPlugin("dk.dit.navn.minmodmenu", "MinModMenu", "2.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.Instance | BindingFlags.Static;

        static readonly string[] JumpFields =
        {
            "maxJumpSpeed", "jumpMultiplier", "fastJumpMultiplier", "slowJumpMultiplier"
        };

        static readonly string[] SpeedFields = { "velocityLimit", "slideVelocityLimit" };

        static readonly Color[] ThemeBg =
        {
            new Color(0.05f, 0.05f, 0.08f), new Color(0.10f, 0.03f, 0.12f), new Color(0.02f, 0.08f, 0.05f)
        };
        static readonly Color[] ThemeBtn =
        {
            new Color(0.15f, 0.35f, 0.70f), new Color(0.55f, 0.15f, 0.60f), new Color(0.10f, 0.50f, 0.30f)
        };
        static readonly string[] ThemeName = { "Blå", "Lilla", "Grøn" };

        // ---------- Spil-typer (alt via reflection, så koden kompilerer uanset version) ----------
        Type playerType, pollerType, photonType, textMeshType, fontType, physType, rbType;
        readonly Dictionary<string, FieldInfo> jumpFields = new Dictionary<string, FieldInfo>();
        readonly Dictionary<string, FieldInfo> speedFields = new Dictionary<string, FieldInfo>();
        readonly Dictionary<string, float> jumpOrig = new Dictionary<string, float>();
        readonly Dictionary<string, float> speedOrig = new Dictionary<string, float>();
        bool jumpApplied, speedApplied, gravApplied;
        Vector3 origGravity;
        Component rbComp;
        PropertyInfo rbVel;

        // ---------- Indstillinger ----------
        bool jumpOn, speedOn, lowGravOn, flyOn;
        int theme;
        float boostAmount = 1.3f;
        bool menuOpen;
        bool prevY;

        // ---------- Menu ----------
        class Btn
        {
            public float X, Y, W, H;
            public Action OnPress;
            public Func<string> Label;
            public Func<bool> On;
            public Component Text;
            public Renderer Rend;
            public string LastText;
        }

        GameObject root;
        Renderer bgRend;
        readonly List<Btn> buttons = new List<Btn>();
        Component statusText;
        object font;
        Material baseMat;
        float lastPress;
        string status = "Starter...";

        void Awake()
        {
            Assembly asm = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "Assembly-CSharp") { asm = a; break; }

            if (asm != null)
            {
                playerType = FindType(asm, "GTPlayer");
                pollerType = FindType(asm, "ControllerInputPoller");
            }

            photonType = Type.GetType("Photon.Pun.PhotonNetwork, PhotonUnityNetworking");
            textMeshType = Type.GetType("UnityEngine.TextMesh, UnityEngine.TextRenderingModule");
            fontType = Type.GetType("UnityEngine.Font, UnityEngine.TextRenderingModule");
            physType = Type.GetType("UnityEngine.Physics, UnityEngine.PhysicsModule");
            rbType = Type.GetType("UnityEngine.Rigidbody, UnityEngine.PhysicsModule");

            if (playerType == null) { status = "GTPlayer ikke fundet"; Logger.LogError(status); return; }

            CollectFields(JumpFields, jumpFields);
            CollectFields(SpeedFields, speedFields);
            if (pollerType == null) Logger.LogWarning("ControllerInputPoller ikke fundet (Y-knap virker ikke, brug F1)");
            status = (jumpFields.Count + speedFields.Count) > 0 ? "Klar" : "Ingen felter fundet";
        }

        void CollectFields(string[] names, Dictionary<string, FieldInfo> into)
        {
            foreach (var name in names)
            {
                var f = playerType.GetField(name, All);
                if (f != null && f.FieldType == typeof(float) && !f.IsStatic)
                {
                    into[name] = f;
                    Logger.LogInfo("Fandt felt: " + name);
                }
            }
        }

        static Type FindType(Assembly asm, string name)
        {
            try
            {
                foreach (var t in asm.GetTypes())
                    if (t.Name == name) return t;
            }
            catch (ReflectionTypeLoadException e)
            {
                foreach (var t in e.Types)
                    if (t != null && t.Name == name) return t;
            }
            return null;
        }

        // ---------- Hjælpefunktioner ----------
        static object GetStatic(Type t)
        {
            if (t == null) return null;
            foreach (var n in new[] { "Instance", "instance" })
            {
                var p = t.GetProperty(n, All);
                if (p != null) { try { return p.GetValue(null, null); } catch { } }
            }
            foreach (var n in new[] { "instance", "_instance", "Instance" })
            {
                var f = t.GetField(n, All);
                if (f != null) { try { return f.GetValue(null); } catch { } }
            }
            return null;
        }

        static object GetMember(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType();
            var f = t.GetField(name, All);
            if (f != null) return f.GetValue(o);
            var p = t.GetProperty(name, All);
            if (p != null) return p.GetValue(o, null);
            return null;
        }

        static void SetProp(object o, string name, object v)
        {
            if (o == null) return;
            var p = o.GetType().GetProperty(name);
            if (p == null) return;
            if (p.PropertyType.IsEnum && v is int) v = Enum.ToObject(p.PropertyType, (int)v);
            p.SetValue(o, v, null);
        }

        Transform FindHand(object player, string[] names)
        {
            foreach (var n in names)
            {
                var m = GetMember(player, n) as Transform;
                if (m != null) return m;
            }
            return null;
        }

        bool InPrivateRoom()
        {
            try
            {
                if (photonType == null) return false;
                var inRoom = (bool)photonType.GetProperty("InRoom").GetValue(null, null);
                if (!inRoom) return false;
                var room = photonType.GetProperty("CurrentRoom").GetValue(null, null);
                if (room == null) return false;
                var visible = (bool)room.GetType().GetProperty("IsVisible").GetValue(room, null);
                return !visible;
            }
            catch { return false; }
        }

        bool YPressed()
        {
            try
            {
                var poller = GetStatic(pollerType);
                var v = GetMember(poller, "leftControllerSecondaryButton");
                if (v is bool) return (bool)v;
            }
            catch { }
            return false;
        }

        // ---------- Hoved-loop ----------
        void Update()
        {
            // Åbn/luk menu: Y på venstre controller (eller F1 på PC-tastatur)
            bool y = YPressed();
            if ((y && !prevY) || Input.GetKeyDown(KeyCode.F1)) menuOpen = !menuOpen;
            prevY = y;

            var p = GetStatic(playerType);
            ApplyBoost(p);

            if (!menuOpen)
            {
                if (root != null) root.SetActive(false);
                return;
            }

            if (root == null) BuildMenu();
            if (root == null) return;
            root.SetActive(true);

            var leftHand = FindHand(p, new[] { "leftHandFollower", "leftHandTransform" });
            var rightHand = FindHand(p, new[] { "rightHandFollower", "rightHandTransform" });
            var cam = Camera.main;
            if (cam == null) return;

            // Menuen sidder over venstre hånd og vender mod dit hoved
            Vector3 anchor = leftHand != null
                ? leftHand.position + Vector3.up * 0.22f
                : cam.transform.position + cam.transform.forward * 0.5f;
            root.transform.position = anchor;
            Vector3 away = anchor - cam.transform.position;
            if (away.sqrMagnitude > 0.0001f) root.transform.rotation = Quaternion.LookRotation(away);

            // Opdater tekster
            foreach (var b in buttons)
            {
                string s = b.Label();
                if (s != b.LastText) { SetProp(b.Text, "text", s); b.LastText = s; }
            }
            if (bgRend != null) bgRend.material.color = ThemeBg[theme];
            foreach (var b in buttons)
                if (b.Rend != null)
                    b.Rend.material.color = (b.On != null && b.On()) ? new Color(0.1f, 0.65f, 0.2f) : ThemeBtn[theme];
            SetProp(statusText, "text", InPrivateRoom() ? "Privat rum: aktiv" : "Ikke privat rum: slået fra");

            // Tryk med højre pegefinger/hånd
            if (rightHand != null && Time.time - lastPress > 0.35f)
            {
                Vector3 lp = root.transform.InverseTransformPoint(rightHand.position);
                foreach (var b in buttons)
                {
                    if (Mathf.Abs(lp.x - b.X) < b.W * 0.5f &&
                        Mathf.Abs(lp.y - b.Y) < b.H * 0.5f &&
                        Mathf.Abs(lp.z) < 0.05f)
                    {
                        lastPress = Time.time;
                        b.OnPress();
                        break;
                    }
                }
            }
        }

        void ApplyBoost(object p)
        {
            if (p == null) return;
            bool priv = InPrivateRoom();

            ApplyGroup(p, jumpFields, jumpOrig, priv && jumpOn, boostAmount, ref jumpApplied);
            ApplyGroup(p, speedFields, speedOrig, priv && speedOn, boostAmount, ref speedApplied);
            ApplyGravity(priv && lowGravOn);
            if (priv && flyOn) Fly(p);
        }

        static void ApplyGroup(object p, Dictionary<string, FieldInfo> fs, Dictionary<string, float> orig,
                               bool active, float mult, ref bool applied)
        {
            if (fs.Count == 0) return;
            if (active)
            {
                foreach (var kv in fs)
                {
                    if (!orig.ContainsKey(kv.Key))
                        orig[kv.Key] = (float)kv.Value.GetValue(p);
                    kv.Value.SetValue(p, orig[kv.Key] * mult);
                }
                applied = true;
            }
            else if (applied)
            {
                foreach (var kv in fs)
                    if (orig.ContainsKey(kv.Key))
                        kv.Value.SetValue(p, orig[kv.Key]);
                applied = false;
            }
        }

        void ApplyGravity(bool active)
        {
            if (physType == null) return;
            var prop = physType.GetProperty("gravity");
            if (prop == null) return;
            try
            {
                if (active)
                {
                    if (!gravApplied) origGravity = (Vector3)prop.GetValue(null, null);
                    prop.SetValue(null, origGravity * (1f / boostAmount), null);
                    gravApplied = true;
                }
                else if (gravApplied)
                {
                    prop.SetValue(null, origGravity, null);
                    gravApplied = false;
                }
            }
            catch (Exception e) { Logger.LogWarning("Tyngdekraft: " + e.Message); }
        }

        // Hold højre trigger nede for at flyve i den retning, du kigger
        void Fly(object p)
        {
            try
            {
                var comp = p as Component;
                if (comp == null || rbType == null || Camera.main == null) return;
                if (rbComp == null)
                {
                    rbComp = comp.GetComponent(rbType);
                    if (rbComp == null) return;
                    rbVel = rbType.GetProperty("velocity");
                }
                if (rbVel == null) return;
                var trig = GetMember(GetStatic(pollerType), "rightControllerIndexFloat");
                if (trig is float && (float)trig > 0.5f)
                    rbVel.SetValue(rbComp, Camera.main.transform.forward * (4f * boostAmount), null);
            }
            catch (Exception e) { Logger.LogWarning("Flyve: " + e.Message); }
        }

        // ---------- Byg menuen ----------
        void BuildMenu()
        {
            try
            {
                // Materiale, der virker uden lys
                Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Hidden/Internal-Colored");
                if (sh != null) baseMat = new Material(sh);

                // Indbygget font
                if (fontType != null)
                {
                    font = Resources.GetBuiltinResource(fontType, "LegacyRuntime.ttf");
                    if (font == null) font = Resources.GetBuiltinResource(fontType, "Arial.ttf");
                }

                root = new GameObject("MinModMenuRoot");
                DontDestroyOnLoad(root);

                // Baggrund
                bgRend = MakeBox("bg", 0f, 0.05f, 0.40f, 0.36f, 0.004f, ThemeBg[theme]);

                MakeText(0f, 0.205f, 0.0045f, Color.white, "MOD MENU");
                statusText = MakeText(0f, 0.17f, 0.0030f, new Color(0.7f, 0.9f, 1f), "...");

                AddButton(-0.09f, 0.115f, 0.17f, 0.05f, () => "Hop " + (jumpOn ? "TIL" : "FRA"),
                    () => jumpOn = !jumpOn, () => jumpOn);
                AddButton(0.09f, 0.115f, 0.17f, 0.05f, () => "Fart " + (speedOn ? "TIL" : "FRA"),
                    () => speedOn = !speedOn, () => speedOn);

                AddButton(-0.09f, 0.055f, 0.17f, 0.05f, () => "Lav tyngde " + (lowGravOn ? "TIL" : "FRA"),
                    () => lowGravOn = !lowGravOn, () => lowGravOn);
                AddButton(0.09f, 0.055f, 0.17f, 0.05f, () => "Flyv " + (flyOn ? "TIL" : "FRA"),
                    () => flyOn = !flyOn, () => flyOn);

                AddButton(-0.14f, -0.005f, 0.08f, 0.05f, () => "-",
                    () => boostAmount = Mathf.Max(1f, boostAmount - 0.1f), null);
                AddButton(0.14f, -0.005f, 0.08f, 0.05f, () => "+",
                    () => boostAmount = Mathf.Min(2.5f, boostAmount + 0.1f), null);

                // Visning af styrke (ingen knap)
                var strength = MakeText(0f, -0.005f, 0.0036f, Color.white, "");
                buttons.Add(new Btn
                {
                    X = 999f, Y = 999f, W = 0f, H = 0f, OnPress = () => { },
                    Label = () => "Styrke " + boostAmount.ToString("0.0") + "x",
                    Text = strength
                });

                AddButton(-0.09f, -0.065f, 0.17f, 0.05f, () => "Tema: " + ThemeName[theme],
                    () => theme = (theme + 1) % ThemeName.Length, null);
                AddButton(0.09f, -0.065f, 0.17f, 0.05f, () => "Luk menu",
                    () => menuOpen = false, null);

                status = "Menu bygget";
            }
            catch (Exception e)
            {
                Logger.LogError("Kunne ikke bygge menu: " + e);
                status = "Menu-fejl";
                if (root != null) Destroy(root);
                root = null;
                menuOpen = false;
            }
        }

        Renderer MakeBox(string name, float x, float y, float w, float h, float d, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;

            // Fjern collider, så menuen ikke skubber til dig i spillet
            var colType = Type.GetType("UnityEngine.Collider, UnityEngine.PhysicsModule");
            if (colType != null)
            {
                var col = go.GetComponent(colType);
                if (col != null) DestroyImmediate(col);
            }

            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = new Vector3(x, y, 0f);
            go.transform.localScale = new Vector3(w, h, d);

            var r = go.GetComponent<Renderer>();
            if (baseMat != null) r.material = new Material(baseMat);
            r.material.color = c;
            return r;
        }

        Component MakeText(float x, float y, float charSize, Color c, string s)
        {
            if (textMeshType == null) return null;
            var go = new GameObject("text");
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = new Vector3(x, y, -0.006f);

            var tm = go.AddComponent(textMeshType);
            SetProp(tm, "fontSize", 64);
            SetProp(tm, "characterSize", charSize);
            SetProp(tm, "anchor", 4);     // MiddleCenter
            SetProp(tm, "alignment", 1);  // Center
            SetProp(tm, "color", c);
            SetProp(tm, "text", s);

            if (font != null)
            {
                SetProp(tm, "font", font);
                var mr = go.GetComponent<MeshRenderer>();
                var matProp = fontType.GetProperty("material");
                if (mr != null && matProp != null)
                    mr.material = (Material)matProp.GetValue(font, null);
            }
            return tm;
        }

        void AddButton(float x, float y, float w, float h, Func<string> label, Action onPress, Func<bool> on)
        {
            var rend = MakeBox("btn", x, y, w, h, 0.008f, ThemeBtn[theme]);
            var text = MakeText(x, y, 0.0030f, Color.white, label());
            buttons.Add(new Btn { X = x, Y = y, W = w, H = h, OnPress = onPress, Label = label, On = on, Text = text, Rend = rend });
        }

        void OnDestroy()
        {
            if (root != null) Destroy(root);
        }
    }
}
