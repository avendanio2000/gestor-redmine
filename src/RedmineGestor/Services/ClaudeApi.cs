using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace RedmineGestor.Services;

/// <summary>Resumen con la API de Claude y una clave propia (se paga por uso), con el SDK oficial de Anthropic.</summary>
public static class ClaudeApi
{
    // los mismos tres modelos que se eligen en el panel de resumen
    private static string ModelId(string chosen) => chosen switch
    {
        "opus" => "claude-opus-5-5",
        "sonnet" => "claude-sonnet-5-5",
        _ => "claude-haiku-5-5",
    };

    private static AnthropicClient Client(string key) => new() { ApiKey = key, Timeout = TimeSpan.FromMinutes(3) };

    /// <summary>Comprueba que la clave sirva sin gastar nada (solo pide la lista de modelos).</summary>
    public static async Task TestAsync(string key, CancellationToken ct)
    {
        try { await Client(key).Models.List(cancellationToken: ct); }
        catch (AnthropicApiException ex) { throw Explain(ex); }
        catch (AnthropicIOException ex) { throw new InvalidOperationException("No se pudo llegar a la API de Claude: " + ex.Message); }
    }

    public static async Task<Summary> SummarizeAsync(string key, string chosen, string instructions, string document, CancellationToken ct)
    {
        var model = ModelId(chosen);
        var request = new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = instructions,
            Messages = [new BetaUserMessageParam { Content = document }],
        };
        // Sonnet y Opus pueden declinar un pedido: se deja que la API lo reintente sola con otro modelo
        if (model != "claude-haiku-5-5")
            request = request with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };

        try
        {
            var response = await Client(key).Beta.Messages.Create(request, ct);
            if (response.StopReason?.Raw() == "refusal")
                throw new InvalidOperationException("Claude no resumió este documento (lo declinó por sus políticas de uso).");

            var text = string.Join("\n", response.Content.Select(block => block.Value).OfType<BetaTextBlock>().Select(block => block.Text)).Trim();
            if (text.Length == 0) throw new InvalidOperationException("Claude no devolvió ningún resumen.");
            if (response.StopReason?.Raw() == "max_tokens") text += "\n(El resumen quedó cortado.)";

            var usage = response.Usage;
            return new Summary
            {
                Text = text,
                Date = DateTime.Now,
                Model = response.Model.Raw() + " (clave de API)",
                InputTokens = usage.InputTokens + (usage.CacheCreationInputTokens ?? 0) + (usage.CacheReadInputTokens ?? 0),
                OutputTokens = usage.OutputTokens,
            };
        }
        catch (AnthropicApiException ex) { throw Explain(ex); }
        catch (AnthropicIOException ex) { throw new InvalidOperationException("No se pudo llegar a la API de Claude: " + ex.Message); }
    }

    private static InvalidOperationException Explain(AnthropicApiException error) => new(error switch
    {
        AnthropicUnauthorizedException => "La clave de API de Claude no es válida.",
        AnthropicForbiddenException => "La clave de API de Claude no tiene permiso para usar ese modelo.",
        AnthropicRateLimitException => "Se alcanzó el límite de pedidos de la API de Claude: esperá un momento y reintentá.",
        Anthropic5xxException => "La API de Claude está con problemas: probá más tarde.",
        _ => "La API de Claude respondió: " + (error.Message.Length > 300 ? error.Message[..300] + "…" : error.Message),
    });
}
