using System.Runtime.InteropServices;

namespace SmartNetSwitch;

/// <summary>
/// Every text the user sees. English is the default; Spanish is used when Windows is in
/// Spanish or when the user picks it from the tray menu.
/// </summary>
public static class T
{
    [DllImport("kernel32.dll")] static extern ushort GetUserDefaultUILanguage();

    public static bool Es { get; private set; }

    /// <summary>"en" or "es" force that language; anything else follows the Windows display language.</summary>
    public static void Use(string? language) => Es = language switch
    {
        "es" => true,
        "en" => false,
        _ => (GetUserDefaultUILanguage() & 0x3FF) == 0x0A,   // primary language id: Spanish
    };

    static string P(string en, string es) => Es ? es : en;

    // ---- menu ----
    public static string UseWifi => P("Use Wi-Fi", "Salir por Wi-Fi");
    public static string UseCable => P("Use Ethernet", "Salir por cable");
    public static string MoveConnections => P("Also move connections that are already open", "Mover también las conexiones ya abiertas");
    public static string StartWithWindows => P("Start with Windows", "Iniciar con Windows");
    public static string Language => P("Language", "Idioma");
    public static string LanguageAuto => P("Same as Windows", "El de Windows");
    public static string InstallItem => P("Install…", "Instalar…");
    public static string UninstallItem => P("Uninstall…", "Desinstalar…");
    public static string Exit => P("Exit", "Cerrar");

    // ---- state ----
    public static string LinkName(Link l) => l switch
    {
        Link.Wifi => "Wi-Fi",
        Link.Cable => P("Ethernet", "cable"),
        _ => P("another adapter", "otro adaptador"),
    };

    public static string Title(NetState s) => s.Egress switch
    {
        Link.Wifi => P("Using Wi-Fi", "Saliendo por Wi-Fi"),
        Link.Cable => P("Using Ethernet", "Saliendo por cable"),
        Link.Other => P("Using ", "Saliendo por ") + (s.EgressAdapter?.Name ?? LinkName(Link.Other)),
        _ => P("No route to the internet", "Sin salida a internet"),
    };

    public static string Switching(Link target) => P($"Switching to {LinkName(target)}…", $"Cambiando a {LinkName(target)}…");
    public static string ClickHint(Link next) => P($"Click: switch to {LinkName(next)}", $"Clic: cambiar a {LinkName(next)}");
    public static string ShortcutTip(string title, string? mismatch, Link next) =>
        $"{title}{(mismatch is null ? "" : $" ({mismatch})")}. " + P($"Click to switch to {LinkName(next)}.", $"Clic para cambiar a {LinkName(next)}.");
    public static string ShortcutAbout => P("Shows whether Windows goes out through Wi-Fi or Ethernet, and switches it.",
        "Muestra si Windows sale por Wi-Fi o por cable, y lo alterna.");

    public static string PreferCableNotConnected => P("You prefer Ethernet, but it is not connected", "Prefieres cable, pero no está conectado");
    public static string PreferCableButWifi => P("You prefer Ethernet, but Windows is using Wi-Fi", "Prefieres cable, pero Windows sale por Wi-Fi");
    public static string PreferWifiNotConnected => P("You prefer Wi-Fi, but it is not connected", "Prefieres Wi-Fi, pero no está conectado");
    public static string PreferWifiButCable => P("You prefer Wi-Fi, but Windows is using Ethernet", "Prefieres Wi-Fi, pero Windows sale por cable");

    // ---- notifications ----
    public static string WifiNotConnected => P("Wi-Fi is not connected", "El Wi-Fi no está conectado");
    public static string NothingToChange(string title) => P("Nothing to change. ", "No hay nada que cambiar. ") + title + ".";
    public static string CableNotConnected => P("Ethernet is not connected", "El cable no está conectado");
    public static string CablePreferredLater => P("Saved as your preference: Windows will use Ethernet as soon as you plug it in.",
        "Queda como preferido: saldrá por cable en cuanto lo conectes.");
    public static string CouldNotSwitch(Link target) => P($"Could not switch to {LinkName(target)}", $"No se pudo cambiar a {LinkName(target)}");
    public static string NoAdmin => P("Administrator permission was not granted.", "No se obtuvo permiso de administrador.");
    public static string NoResponse => P("The elevated change did not answer.", "El cambio con permisos de administrador no respondió.");
    public static string RunningInTray => P("SmartNetSwitch is running here", "SmartNetSwitch está aquí");
    public static string RunningInTrayHint => P("Click the icon to switch. Right-click for options and to install.",
        "Clic en el icono para alternar. Clic derecho para ver opciones e instalar.");

    // ---- the elevated worker ----
    public static string InvalidTarget => P("Invalid target: use Wifi or Cable.", "Destino no válido: use Wifi o Cable.");
    public static string WifiNotChosen => P("Windows did not pick Wi-Fi even with the lowest metric.", "Windows no eligió el Wi-Fi aun con la métrica más baja.");
    public static string CableNotChosen => P("Windows did not pick Ethernet.", "Windows no eligió el cable.");

    // ---- install / uninstall ----
    public static string Installed => P(
        "SmartNetSwitch is installed and running in the tray.\n\nTo keep it on the taskbar, open Start, find SmartNetSwitch, right-click it and choose \"Pin to taskbar\". The pinned icon shows the adapter Windows is really using.",
        "SmartNetSwitch quedó instalado y corriendo en la bandeja.\n\nPara tenerlo en la barra de tareas, abre Inicio, busca SmartNetSwitch, clic derecho y \"Anclar a la barra de tareas\". El icono anclado muestra el adaptador que Windows usa de verdad.");
    public static string InstallCancelled => P("Installation needs administrator permission and it was not granted. Nothing was changed.",
        "La instalación necesita permiso de administrador y no se obtuvo. No se cambió nada.");
    public static string InstallFailed(int code) => P($"Installation failed (code {code}).", $"La instalación falló (código {code}).");
    public static string ConfirmUninstall => P(
        "Remove SmartNetSwitch, its shortcuts, its scheduled tasks and its settings?\n\nThe Wi-Fi metric goes back to automatic.",
        "¿Quitar SmartNetSwitch, sus accesos directos, sus tareas programadas y su configuración?\n\nLa métrica del Wi-Fi vuelve a automática.");
    public static string Uninstalled => P("SmartNetSwitch was removed.", "SmartNetSwitch se quitó.");
    public static string UninstallCancelled => P("Uninstalling needs administrator permission and it was not granted. Shortcuts and startup entry were removed; the program files and scheduled tasks remain.",
        "La desinstalación necesita permiso de administrador y no se obtuvo. Se quitaron los accesos directos y el arranque; quedan los archivos del programa y las tareas programadas.");
}
