namespace RedmineGestor.Services;

/// <summary>
/// Lectura en voz alta con las voces SAPI5 instaladas en Windows (64 bits). Usa el componente SAPI.SpVoice sin
/// paquetes externos. Se usa desde el hilo de la interfaz.
/// </summary>
public sealed class Speaker : IDisposable
{
    private const int Async = 1, PurgeBeforeSpeak = 2, IsXml = 8, NotXml = 16;

    // Hay voces (las IVONA) cuyo audio termina apenas 60 ms después de la última sílaba y la salida de sonido
    // se come ese final: se agrega un silencio detrás de la lectura.
    private const string Tail = "<silence msec=\"800\"/>";

    private dynamic? _voice;
    private int _stream; // número que SAPI dio al texto; el silencio del final es otro

    private dynamic Voice => _voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice")
        ?? throw new InvalidOperationException("Windows no tiene el sintetizador de voz SAPI."))!;

    /// <summary>Nombres de las voces instaladas, las de español primero.</summary>
    public List<string> VoiceNames()
    {
        var voices = new List<(string Name, bool Spanish)>();
        dynamic tokens = Voice.GetVoices();
        for (int i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            voices.Add(((string)token.GetDescription(), IsSpanish(token)));
        }
        return voices.OrderByDescending(v => v.Spanish).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).Select(v => v.Name).ToList();
    }

    // el idioma viene en hexadecimal; los españoles terminan en "0a" (c0a, 80a, 2c0a…)
    private static bool IsSpanish(dynamic token)
    {
        try { return ((string)token.GetAttribute("Language")).Split(';')[0].EndsWith("0a", StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    /// <summary>La voz pedida si está instalada; si no, la primera en español.</summary>
    public string Resolve(string preferred)
    {
        var names = VoiceNames();
        return names.Contains(preferred) ? preferred : names.FirstOrDefault() ?? "";
    }

    public void Speak(string text, string voiceName)
    {
        dynamic tokens = Voice.GetVoices();
        for (int i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            if ((string)token.GetDescription() != voiceName) continue;
            Voice.Voice = token;
            break;
        }
        _stream = (int)Voice.Speak(text, Async | PurgeBeforeSpeak | NotXml);
        Voice.Speak(Tail, Async | IsXml); // sin purgar: queda en cola detrás del texto
    }

    public void Stop()
    {
        if (_voice != null) _voice.Speak("", Async | PurgeBeforeSpeak);
    }

    /// <summary>Posición y largo, en el texto pasado a Speak, de la palabra que está sonando; null si no hay.</summary>
    public (int Start, int Length)? CurrentWord
    {
        get
        {
            if (_voice is null) return null;
            dynamic status = _voice.Status;
            if ((int)status.CurrentStreamNumber != _stream) return null;
            int length = (int)status.InputWordLength;
            return length > 0 ? ((int)status.InputWordPosition, length) : null;
        }
    }

    /// <summary>true cuando no queda nada por leer.</summary>
    public bool Finished => _voice is null || (bool)_voice!.WaitUntilDone(0);

    /// <summary>Volumen 0-100 (para pruebas silenciosas).</summary>
    public int Volume { set => Voice.Volume = value; }

    public void Dispose()
    {
        Stop();
        _voice = null;
    }
}
