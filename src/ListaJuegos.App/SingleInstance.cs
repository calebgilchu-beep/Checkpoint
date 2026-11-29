using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace ListaJuegos.App;

/// <summary>
/// Una sola ventana por sesión de Windows. Si Checkpoint ya está abierto, abrirlo otra vez (acceso directo, «Abrir con»,
/// la Jump List de la barra de tareas) manda la ruta a la ventana que ya existe y termina. Si esa ventana no contesta
/// en unos segundos, se abre una nueva como antes: nunca se queda sin abrir.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    // «Local\» = solo esta sesión de Windows; con el id de sesión, el canal tampoco choca con otro usuario conectado.
    private static readonly string Name = $"Checkpoint.ListaJuegos.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    public bool IsFirst { get; }

    private SingleInstance(Mutex m, bool first) { _mutex = m; IsFirst = first; }

    public static SingleInstance Acquire()
    {
        var m = new Mutex(true, @"Local\" + Name, out var created);
        return new SingleInstance(m, created);
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    private const int AsfwAny = -1;

    /// <summary>Manda la ruta (o nada) a la ventana abierta. false si no responde.</summary>
    public static bool Forward(string? path)
    {
        // Este proceso lo ha lanzado la persona: puede ceder el primer plano a la ventana que ya existe.
        AllowSetForegroundWindow(AsfwAny);
        var until = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < until)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                c.Connect(500);
                var bytes = Encoding.UTF8.GetBytes((path ?? "") + "\n");
                c.Write(bytes, 0, bytes.Length);
                c.Flush();
                return true;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(150);   // la primera ventana aún está arrancando
            }
        }
        return false;
    }

    /// <summary>Escucha a las siguientes instancias. <paramref name="onOpen"/> recibe la ruta (null = solo traer al frente).</summary>
    public void Listen(Action<string?> onOpen)
    {
        if (!IsFirst) return;
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var s = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await s.WaitForConnectionAsync(_stop.Token);
                    using var r = new StreamReader(s, Encoding.UTF8);
                    var line = (await r.ReadLineAsync(_stop.Token))?.Trim();
                    onOpen(string.IsNullOrEmpty(line) ? null : line);
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { await Task.Delay(200); }
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (IsFirst) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex.Dispose();
    }
}
