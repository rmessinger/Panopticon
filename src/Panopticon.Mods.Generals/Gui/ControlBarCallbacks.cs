using System.IO;
using System.Linq;
using Panopticon.Graphics;
using Panopticon.Gui;
using Panopticon.Gui.Wnd;
using Panopticon.Gui.Wnd.Controls;
using Panopticon.Logic.OrderGenerators;
using Panopticon.Logic.Orders;

namespace Panopticon.Mods.Generals.Gui;

[WndCallbacks]
public static class ControlBarCallbacks
{
    private const string GeneralsExpPointsWnd = "GeneralsExpPoints.wnd";

    public static void W3DCommandBarBackgroundDraw(Control control, DrawingContext2D drawingContext)
    {

    }

    public static void ControlBarSystem(Control control, WndWindowMessage message, ControlCallbackContext context)
    {
        switch (message.MessageType)
        {
            case WndWindowMessageType.SelectedButton:
                switch (message.Element.Name)
                {
                    case "ControlBar.wnd:ButtonLarge":
                        ((GeneralsControlBar)context.Game.Scene2D.ControlBar).ToggleSize();
                        break;
                    case "ControlBar.wnd:ButtonOptions":
                        context.WindowManager.PushWindow(Path.Combine("Menus", "QuitMenu.wnd"));
                        break;
                    case "ControlBar.wnd:ButtonGeneral":
                        if (context.WindowManager.TopWindow?.Name == GeneralsExpPointsWnd)
                        {
                            GeneralsExpPointsCallbacks.SetWindow(null);
                            context.WindowManager.PopWindow();
                        }
                        else
                        {
                            var window = context.WindowManager.PushWindow(GeneralsExpPointsWnd);
                            window.Name = GeneralsExpPointsWnd;
                            GeneralsExpPointsCallbacks.SetWindow(window);
                        }

                        break;
                }

                break;
        }
    }

    public static void LeftHUDInput(Control control, WndWindowMessage message, ControlCallbackContext context)
    {
        if (message.MessageType == WndWindowMessageType.MouseMove)
        {
            if (context.Game.GraphicsSettings?.CursorPolicy == CursorMappingPolicy.Enhanced)
            {
                var hasSelectedUnits = context.Game.Scene3D?.LocalPlayer?.SelectedUnits?.Count > 0;
                var minimapCursor = Cursors.CursorForMinimap(
                    hasSelectedUnits,
                    CursorMappingPolicy.Enhanced,
                    context.Game.OrderGenerator?.ActiveGenerator);
                context.Game.Cursors?.SetCursor(minimapCursor, context.Game.CurrentGameTime);
            }

            return;
        }

        if (message.MessageType != WndWindowMessageType.MouseDown
            && message.MessageType != WndWindowMessageType.MouseRightDown)
        {
            return;
        }

        var terrainPosition = context.Game.Scene3D.RadarDrawUtil.RadarToWorldSpace(
            message.MousePosition,
            control.ClientRectangle);

        // TODO: Fix left/right mouse handling
        // - If user has selected units, left mouse should move them and right mouse moves the camera
        // - If user has not selected units, both mouse buttons move the camera
        switch (message.MessageType)
        {
            case WndWindowMessageType.MouseDown: // Left mouse moves selected units
                var unit = context.Game.Scene3D.LocalPlayer.SelectedUnits.LastOrDefault();
                if (unit != null)
                {
                    // TODO: Duplicated in OrderGeneratorSystem
                    unit.OnLocalMove(context.Game.Audio);
                    var order = Order.CreateMoveOrder(context.Game.Scene3D.GetPlayerIndex(context.Game.Scene3D.LocalPlayer), terrainPosition);
                    context.Game.NetworkMessageBuffer.AddLocalOrder(order);
                }

                break;

            case WndWindowMessageType.MouseRightDown: // Right mouse moves camera.
                context.Game.Scene3D.TacticalView.LookAt(terrainPosition);
                break;
        }
    }

    public static void W3DLeftHUDDraw(Control control, DrawingContext2D drawingContext)
    {
        control.Window.Game.Scene3D.RadarDrawUtil.Draw(
            drawingContext,
            control.ClientRectangle);

        // In minimal-HUD mode the pre-rendered bar frame is gone; outline the minimap so it
        // reads against the terrain behind it. The ring follows the aspect-fitted radar
        // rectangle (what Draw renders into) and is pixel-snapped so every side is the same
        // solid width over the image's fractional edges.
        if (control.Window.Game.Scene2D.ControlBar is GeneralsControlBar { MinimalHud: true } &&
            control.Window.Game.Scene3D.RadarDrawUtil.GetMinimapRectangle(control.ClientRectangle) is { } minimapRect)
        {
            drawingContext.DrawPixelSnappedRectangle(
                minimapRect.ToRectangleF(),
                new Mathematics.ColorRgbaF(0, 0, 0, 1),
                3);
        }
    }
}
