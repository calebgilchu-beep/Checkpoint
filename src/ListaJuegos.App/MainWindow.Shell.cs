using System.IO;
using System.Windows;
using System.Windows.Shell;

namespace ListaJuegos.App;

/// <summary>Integración con el shell de Windows: Jump List de la barra de tareas y archivos que llegan de otra instancia.</summary>
public partial class MainWindow
{
    private bool _uiReady;

    /// <summary>
    /// Clic derecho en el icono de la barra de tareas (o en Inicio): las listas recientes. Cada una relanza el .exe con la
    /// ruta, y la instancia única la manda a esta ventana. Son JumpTask y no JumpPath porque JumpPath exige que .txt/.md
    /// estén asociados a Checkpoint.
    /// </summary>
    public void RecentChanged(IReadOnlyList<string> paths)
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        try
        {
            var cat = Lang.T("Recientes", "Recent", "Recentes");
            var jl = new JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            foreach (var p in paths.Where(File.Exists).Take(8))
                jl.JumpItems.Add(new JumpTask
                {
                    Title = Path.GetFileNameWithoutExtension(p),
                    Description = p,
                    ApplicationPath = exe,
                    Arguments = "\"" + p + "\"",
                    IconResourcePath = exe,
                    IconResourceIndex = 0,
                    CustomCategory = cat
                });
            JumpList.SetJumpList(Application.Current, jl);
            jl.Apply();
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { /* la barra de tareas no es imprescindible */ }
    }

    /// <summary>Otra instancia de Checkpoint ha pedido abrir <paramref name="path"/> (o solo mostrar la ventana).</summary>
    public void OpenFromOtherInstance(string? path)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (WindowState == WindowState.Minimized) WindowState = _wasMaximized ? WindowState.Maximized : WindowState.Normal;
            Show();
            Activate();
            if (path == null || !File.Exists(path)) return;
            path = Path.GetFullPath(path);
            // Si la interfaz aún no ha arrancado, se abre al arrancar; si no, pasa por «¿descartar cambios?» como al arrastrar.
            if (!_uiReady) _bridge.StartupFile = path;
            else PostEvent("fileDropped", new { path });
        });
    }
}
