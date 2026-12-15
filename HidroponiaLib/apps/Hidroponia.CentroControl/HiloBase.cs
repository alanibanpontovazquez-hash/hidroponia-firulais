namespace Hidroponia.CentroControl;

/// <summary>Hilo dedicado (System.Threading.Thread) con su propio ciclo.
/// Si una vuelta lanza una excepción, se anota y el hilo sigue vivo en la siguiente vuelta:
/// una falla de un sensor o de la red nunca detiene el resto del centro de control.</summary>
public abstract class HiloBase
{
    private readonly Thread _hilo;
    protected readonly EstadoCompartido Estado;
    protected readonly InfoHilo Info;
    protected CancellationToken Token { get; private set; }

    protected HiloBase(EstadoCompartido estado, string nombre, string descripcion, int segundosMaximos)
    {
        Estado = estado;
        Info = estado.Registrar(nombre, descripcion, segundosMaximos);
        _hilo = new Thread(Ejecutar) { Name = nombre, IsBackground = false };
    }

    public string Nombre => Info.Nombre;
    public bool Vivo => _hilo.IsAlive;

    public void Iniciar(CancellationToken token)
    {
        Token = token;
        _hilo.Start();
    }

    /// <summary>Espera a que el hilo termine su vuelta actual (apagado ordenado).</summary>
    public bool Esperar(TimeSpan maximo) => _hilo.Join(maximo);

    private void Ejecutar()
    {
        try { AlIniciar(); }
        catch (Exception ex) { Info.Error(ex.Message); Estado.Anotar("error", $"{Nombre} al iniciar: {ex.Message}"); }

        while (!Token.IsCancellationRequested)
        {
            try
            {
                Vuelta();
                Info.Latir();
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Info.Error(ex.Message);
                Estado.Anotar("error", $"{Nombre}: {ex.GetType().Name}: {ex.Message}");
                Dormir(TimeSpan.FromSeconds(2));      // evita repetir el error en ráfaga
            }
        }

        try { AlTerminar(); }
        catch (Exception ex) { Console.WriteLine($"  ! {Nombre} al terminar: {ex.Message}"); }
    }

    protected virtual void AlIniciar() { }
    protected abstract void Vuelta();
    protected virtual void AlTerminar() { }

    /// <summary>Duerme sin bloquear el apagado: regresa en cuanto se pide detener.</summary>
    protected void Dormir(TimeSpan tiempo)
    {
        if (tiempo > TimeSpan.Zero) Token.WaitHandle.WaitOne(tiempo);
    }
}
