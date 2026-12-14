using System;
using System.IO;
using KSP.UI.Screens;
using UnityEngine;

namespace SlowMoImpacts
{
    // Stock app launcher button (spec S6.1, S6.2). One per flight scene, owned by SlowMoController.
    // Left click: turn slow-motion on impact on or off. Right click: open or close the settings window.
    // Icon: off (snail alone), on before impact (warning-triangle badge), on at contact (X badge); spec S6.2.
    // Tooltip while the mouse is over the button, drawn with IMGUI in KSP's skin; SlowMoController.OnGUI calls DrawTooltip.
    // Adapted from VolumetricsPerformance 0.3.0 LauncherButton (the owner's own code).
    internal sealed class LauncherButton
    {
        private const ApplicationLauncher.AppScenes Scenes =
            ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW;

        // Icon files in GameData/SlowMoImpacts/Icons/, 38 x 38 pixels, PNG with transparency.
        private static readonly string[] IconNames =
        {
            "slowmo-off", "slowmo-on-predict", "slowmo-on-contact"
        };
        private static Texture2D[] icons;

        // Title line in KSP's yellow tooltip-title colour, then the two usage lines (owner's wording, 8 Dec 2026).
        private const string TooltipText = "<color=#ffd24a><b>Slow-motion Impacts</b></color>\n"
            + "Left-click to Toggle\nRight-click for Settings";
        // The tooltip goes away when the mouse moves this far (pixels) from where the hover started, in case the
        // launcher misses a hover-out callback (for example when the toolbar slides away).
        private const float HoverRadius = 60f;

        private readonly Action onLeftClick;
        private readonly Action onRightClick;
        private ApplicationLauncherButton button;
        private int shownIcon = -1;
        private bool hovering;
        private Vector2 hoverStart;
        private bool tooltipLogged;
        private GUIStyle tooltipStyle;

        internal LauncherButton(Action leftClick, Action rightClick)
        {
            onLeftClick = leftClick;
            onRightClick = rightClick;
        }

        internal void Start()
        {
            GameEvents.onGUIApplicationLauncherReady.Add(OnLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Add(OnLauncherUnreadifying);
            if (ApplicationLauncher.Ready)
            {
                OnLauncherReady();
            }
        }

        internal void Destroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(OnLauncherReady);
            GameEvents.onGUIApplicationLauncherUnreadifying.Remove(OnLauncherUnreadifying);
            RemoveButton();
        }

        // Called every frame by the controller; changes the texture only when the state changes.
        internal void SetState(bool enabled, bool predict)
        {
            try
            {
                if (button == null)
                {
                    return;
                }
                int index = !enabled ? 0 : (predict ? 1 : 2);
                if (index == shownIcon)
                {
                    return;
                }
                button.SetTexture(Icon(index));
                shownIcon = index;
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.SetState", e);
            }
        }

        private void OnLauncherReady()
        {
            try
            {
                if (button != null || ApplicationLauncher.Instance == null)
                {
                    return;
                }
                button = ApplicationLauncher.Instance.AddModApplication(
                    OnTrue, OnFalse, OnHover, OnHoverOut, Nothing, Nothing, Scenes, Icon(0));
                if (button == null)
                {
                    Log.Info("button: not added (launcher returned null)");
                    return;
                }
                button.onRightClick = OnRightClick;
                shownIcon = 0;
                Log.Info("button: added scene=" + HighLogic.LoadedScene);
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnLauncherReady", e);
            }
        }

        private void OnLauncherUnreadifying(GameScenes scene)
        {
            try
            {
                RemoveButton();
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnLauncherUnreadifying", e);
            }
        }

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

        // The stock button is a two-state toggle. It is set back to "off" at once (without callbacks),
        // so every left click arrives here as OnTrue and the button never stays highlighted.
        private void OnTrue()
        {
            try
            {
                if (button != null)
                {
                    button.SetFalse(false);
                }
                if (onLeftClick != null)
                {
                    onLeftClick();
                }
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnTrue", e);
            }
        }

        private void OnFalse()
        {
        }

        private void OnRightClick()
        {
            try
            {
                if (onRightClick != null)
                {
                    onRightClick();
                }
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnRightClick", e);
            }
        }

        private void OnHover()
        {
            try
            {
                hovering = true;
                hoverStart = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnHover", e);
            }
        }

        private void OnHoverOut()
        {
            try
            {
                hovering = false;
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.OnHoverOut", e);
            }
        }

        // Called from SlowMoController.OnGUI while the settings window is closed.
        internal void DrawTooltip()
        {
            try
            {
                if (!hovering || button == null)
                {
                    return;
                }
                Vector2 now = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                if ((now - hoverStart).magnitude > HoverRadius)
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
                float mouseX = now.x;
                float mouseY = Screen.height - now.y;
                // Above the cursor when the toolbar is in the lower half, below it otherwise (flight toolbar is top right).
                float x = Mathf.Clamp(mouseX - size.x / 2f, 4f, Mathf.Max(4f, Screen.width - size.x - 4f));
                float y = mouseY > Screen.height / 2f ? mouseY - size.y - 16f : mouseY + 24f;
                y = Mathf.Clamp(y, 4f, Mathf.Max(4f, Screen.height - size.y - 4f));
                GUI.Box(new Rect(x, y, size.x, size.y), content, tooltipStyle);

                if (!tooltipLogged)
                {
                    tooltipLogged = true;
                    Log.Info("button: tooltip shown scene=" + HighLogic.LoadedScene);
                }
            }
            catch (Exception e)
            {
                Log.Error("LauncherButton.DrawTooltip", e);
            }
        }

        private static void Nothing()
        {
        }

        private static Texture2D Icon(int index)
        {
            if (icons == null)
            {
                icons = new Texture2D[IconNames.Length];
                for (int i = 0; i < IconNames.Length; i++)
                {
                    icons[i] = LoadIcon(IconNames[i], i);
                }
            }
            return icons[index];
        }

        // Toolbar icon, or a plain fallback square with one log line naming the path tried (spec S6.2, L6).
        private static Texture2D LoadIcon(string name, int index)
        {
            string path;
            Texture2D texture = LoadPng(name, out path);
            if (texture != null)
            {
                return texture;
            }
            Log.Info("button: icon " + name + ".png missing or unreadable at " + path + ", using a plain square");
            return Fallback(index);
        }

        // Reads GameData/SlowMoImpacts/Icons/<name>.png from the file bytes, not through KSP's GameDatabase, so the
        // texture-quality setting cannot shrink and blur it. Returns null when the file is missing or unreadable;
        // the caller logs it. Also used by the settings window for its mode-button images (spec S6.3c).
        internal static Texture2D LoadPng(string name, out string path)
        {
            path = Path.Combine(Path.Combine(Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "GameData"),
                "SlowMoImpacts"), "Icons"), name + ".png");
            try
            {
                if (File.Exists(path))
                {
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

        private static Texture2D Fallback(int index)
        {
            Color fill = index == 0 ? new Color(0.18f, 0.2f, 0.21f, 1f) : new Color(0.85f, 0.85f, 0.85f, 1f);
            Color edge = index == 0 ? new Color(0.5f, 0.5f, 0.5f, 1f) : (index == 1 ? new Color(1f, 0.82f, 0.12f, 1f) : new Color(0.88f, 0.13f, 0.13f, 1f));
            const int size = 38;
            Texture2D texture = new Texture2D(size, size, TextureFormat.ARGB32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool border = x < 4 || y < 4 || x >= size - 4 || y >= size - 4;
                    texture.SetPixel(x, y, border ? edge : fill);
                }
            }
            texture.Apply();
            return texture;
        }
    }
}
