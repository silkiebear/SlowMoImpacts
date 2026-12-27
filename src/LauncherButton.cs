using System;
using System.IO;
using KSP.UI.Screens;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// The mod's button in KSP's own toolbar (the "application launcher"), in flight and in the map view. Left click switches the
    /// mod on or off, right click opens the settings. The picture shows the state: a snail, with a badge when the mod is on. One
    /// per flight scene, owned by the controller.
    /// </summary>
    internal sealed class LauncherButton
    {
        /// <summary>Where the button shows.</summary>
        private const ApplicationLauncher.AppScenes Scenes = ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW;

        /// <summary>Place of the picture "off" in <see cref="IconNames"/>.</summary>
        private const int IconOff = 0;

        /// <summary>Place of the picture "on, before impact".</summary>
        private const int IconPredict = 1;

        /// <summary>Place of the picture "on, at impact".</summary>
        private const int IconContact = 2;

        /// <summary>The picture files in the mod's Icons folder, without ".png". 38 x 38 pixels, with transparency.</summary>
        private static readonly string[] IconNames = { "slowmo-off", "slowmo-on-predict", "slowmo-on-contact" };

        /// <summary>Size of the pictures in pixels.</summary>
        private const int IconSize = 38;

        /// <summary>Shown while the mouse is over the button. The first line has the yellow of KSP's tooltip titles.</summary>
        private const string TooltipText = "<color=#ffd24a><b>Slow-motion Impacts</b></color>\nLeft-click to Toggle\nRight-click for Settings";

        /// <summary>
        /// The tooltip goes away when the mouse has moved this many pixels, in case KSP forgets to say that it has left the
        /// button (for example when the toolbar slides away).
        /// </summary>
        private const float HoverRadius = 60f;

        /// <summary>The loaded pictures. Static, so they are loaded only once per game run.</summary>
        private static Texture2D[] icons;

        /// <summary>Called on a left click.</summary>
        private readonly Action onLeftClick;

        /// <summary>Called on a right click.</summary>
        private readonly Action onRightClick;

        /// <summary>KSP's button, or null while there is none.</summary>
        private ApplicationLauncherButton button;

        /// <summary>The picture the button shows now; -1 when there is no button.</summary>
        private int shownIcon = -1;

        /// <summary>The mouse is over the button.</summary>
        private bool hovering;

        /// <summary>Where the mouse was when it came over the button.</summary>
        private Vector2 hoverStart;

        /// <summary>The first tooltip of the scene has been logged.</summary>
        private bool tooltipLogged;

        /// <summary>Look of the tooltip; made when it is first drawn.</summary>
        private GUIStyle tooltipStyle;

        /// <summary>Makes the object; the button itself appears with <see cref="Start"/>.</summary>
        internal LauncherButton(Action leftClick, Action rightClick)
        {
            onLeftClick = leftClick;
            onRightClick = rightClick;
        }

        /// <summary>Adds the button, now or as soon as KSP's toolbar is ready.</summary>
        internal void Start()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Add(OnLauncherUnreadifying);
            if (ApplicationLauncher.Ready)
            {
                OnLauncherReady();
            }
        }

        /// <summary>Removes the button at the end of the scene.</summary>
        internal void Destroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Remove(OnLauncherUnreadifying);
            RemoveButton();
        }

        /// <summary>Call every frame: shows the picture for this state. Does nothing when it is shown already.</summary>
        internal void SetState(bool enabled, bool predict)
        {
            int icon = !enabled ? IconOff : (predict ? IconPredict : IconContact);
            if (button != null && icon != shownIcon)
            {
                button.SetTexture(Icon(icon));
                shownIcon = icon;
            }
        }

        /// <summary>KSP event: the toolbar is there.</summary>
        private void OnLauncherReady()
        {
            try
            {
                if (button != null || ApplicationLauncher.Instance == null)
                {
                    return;
                }
                button = ApplicationLauncher.Instance.AddModApplication(
                    OnTrue, DoNothing, OnHover, OnHoverOut, DoNothing, DoNothing, Scenes, Icon(IconOff));
                if (button == null)
                {
                    Log.Info("button: not added (launcher returned null)");
                    return;
                }
                button.onRightClick = OnRightClick;
                shownIcon = IconOff;
                Log.Info("button: added scene=" + HighLogic.LoadedScene);
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnLauncherReady", e);
            }
        }

        /// <summary>KSP event: the toolbar is about to be taken down.</summary>
        private void OnLauncherUnreadifying(GameScenes scene)
        {
            RemoveButton();
        }

        /// <summary>Takes the button off the toolbar.</summary>
        private void RemoveButton()
        {
            try
            {
                if (button != null && ApplicationLauncher.Instance != null)
                {
                    ApplicationLauncher.Instance.RemoveModApplication(button);
                    Log.Info("button: removed scene=" + HighLogic.LoadedScene);
                }
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.RemoveButton", e);
            }
            button = null;
            shownIcon = -1;
            hovering = false;
        }

        /// <summary>
        /// Left click. KSP's button is a switch that stays pressed after a click. It is released here at once (false = without
        /// calling back), so every click arrives as "switched on".
        ///
        /// Do not rename this method. Mods that manage the toolbar (for example Adjustable Mod Panel) recognise a button by the
        /// name of the DLL plus the name of this method; with another name players would lose their pin and scene settings.
        /// </summary>
        private void OnTrue()
        {
            try
            {
                if (button != null)
                {
                    button.SetFalse(false);
                }
                onLeftClick();
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnTrue", e);
            }
        }

        /// <summary>Right click.</summary>
        private void OnRightClick()
        {
            try
            {
                onRightClick();
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnRightClick", e);
            }
        }

        /// <summary>The mouse has come over the button.</summary>
        private void OnHover()
        {
            hovering = true;
            hoverStart = MousePosition();
        }

        /// <summary>The mouse has left the button.</summary>
        private void OnHoverOut()
        {
            hovering = false;
        }

        /// <summary>For the callbacks of KSP's button that are not needed.</summary>
        private static void DoNothing()
        {
        }

        /// <summary>Mouse position in pixels, counted from the lower left corner of the screen.</summary>
        private static Vector2 MousePosition()
        {
            return new Vector2(Input.mousePosition.x, Input.mousePosition.y);
        }

        /// <summary>Draws the tooltip when the mouse is over the button. Must be called from OnGUI.</summary>
        internal void DrawTooltip()
        {
            if (!hovering || button == null)
            {
                return;
            }
            Vector2 mouse = MousePosition();
            if ((mouse - hoverStart).magnitude > HoverRadius)
            {
                hovering = false;
                return;
            }
            if (tooltipStyle == null)
            {
                tooltipStyle = new GUIStyle(HighLogic.Skin.box);
                tooltipStyle.richText = true;
                tooltipStyle.wordWrap = false;
                tooltipStyle.alignment = TextAnchor.UpperLeft;
                tooltipStyle.normal.textColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            }
            GUIContent content = new GUIContent(TooltipText);
            Vector2 size = tooltipStyle.CalcSize(content);
            float mouseY = Screen.height - mouse.y; // the user interface counts from the top, the mouse from the bottom
            // Centred on the mouse; below it in the upper half of the screen, above it in the lower half; never outside the
            // screen.
            float x = mouse.x - size.x / 2f;
            float y = mouseY > Screen.height / 2f ? mouseY - size.y - 16f : mouseY + 24f;
            x = Mathf.Clamp(x, 4f, Mathf.Max(4f, Screen.width - size.x - 4f));
            y = Mathf.Clamp(y, 4f, Mathf.Max(4f, Screen.height - size.y - 4f));
            GUI.Box(new Rect(x, y, size.x, size.y), content, tooltipStyle);
            if (!tooltipLogged)
            {
                tooltipLogged = true;
                Log.Info("button: tooltip shown scene=" + HighLogic.LoadedScene);
            }
        }

        // ----- Pictures -----

        /// <summary>One of the three pictures. All are loaded at the first call; a missing one becomes a plain square.</summary>
        private static Texture2D Icon(int index)
        {
            if (icons == null)
            {
                icons = new Texture2D[IconNames.Length];
                for (int i = 0; i < icons.Length; i++)
                {
                    string path;
                    icons[i] = LoadPng(IconNames[i], out path);
                    if (icons[i] == null)
                    {
                        Log.Info("button: icon " + IconNames[i] + ".png missing or unreadable at " + path + ", using a plain square");
                        icons[i] = PlainSquare(i);
                    }
                }
            }
            return icons[index];
        }

        /// <summary>
        /// Loads a picture from the mod's Icons folder. The file is read directly instead of through KSP's texture loader, which
        /// would shrink and blur it at low texture quality settings.
        /// </summary>
        /// <param name="name">File name without ".png".</param>
        /// <param name="path">The full path that was tried, for the caller's log line.</param>
        /// <returns>The picture, or null when the file is missing or damaged.</returns>
        internal static Texture2D LoadPng(string name, out string path)
        {
            path = Path.Combine(Settings.ModFolder, "Icons", name + ".png");
            try
            {
                if (File.Exists(path))
                {
                    // The size does not matter: LoadImage sets it to that of the file.
                    Texture2D texture = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                    if (texture.LoadImage(File.ReadAllBytes(path)))
                    {
                        texture.filterMode = FilterMode.Bilinear;
                        texture.wrapMode = TextureWrapMode.Clamp;
                        return texture;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.LoadPng", e);
            }
            return null;
        }

        /// <summary>
        /// A stand-in for a missing picture: a square with a border whose colour tells the state (grey: off, yellow: before
        /// impact, red: at impact).
        /// </summary>
        private static Texture2D PlainSquare(int index)
        {
            const int border = 4;
            Color fill = index == IconOff ? new Color(0.18f, 0.2f, 0.21f, 1f) : new Color(0.85f, 0.85f, 0.85f, 1f);
            Color edge = new Color(0.5f, 0.5f, 0.5f, 1f);
            if (index == IconPredict)
            {
                edge = new Color(1f, 0.82f, 0.12f, 1f);
            }
            else if (index == IconContact)
            {
                edge = new Color(0.88f, 0.13f, 0.13f, 1f);
            }
            Texture2D texture = new Texture2D(IconSize, IconSize, TextureFormat.ARGB32, false);
            for (int y = 0; y < IconSize; y++)
            {
                for (int x = 0; x < IconSize; x++)
                {
                    bool atEdge = x < border || y < border || x >= IconSize - border || y >= IconSize - border;
                    texture.SetPixel(x, y, atEdge ? edge : fill);
                }
            }
            texture.Apply();
            return texture;
        }
    }
}
