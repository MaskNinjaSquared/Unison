// =============================================================================
// SocketContracts
//
// The diagnostic sink the connection code writes to, plus a dictionary helper.
// The IWhatsAppSocket event shapes live in Unison.WhatsAppClient.Abstractions.
//
// These lived at the top of the legacy SocketClient and outlived it.
// =============================================================================
using System;
using System.Collections.Generic;
using Unison.Uwp.Services;

namespace Unison.Uwp.Client
{
    public static class DictionaryExtensions
    {
        public static TValue GetDictionaryValueOrDefault<TKey, TValue>(
            this IDictionary<TKey, TValue> dictionary,
            TKey key,
            TValue defaultValue = default(TValue))
        {
            return dictionary.TryGetValue(key, out var value) ? value : defaultValue;
        }
    }

    /// <summary>
    /// Envia diagnosticos para o depurador E para o SessionLogger.
    /// Debug.WriteLine sozinho so aparece com o depurador anexado -- inviavel no
    /// Windows 10 Mobile. Assim as mensagens ficam legiveis no proprio aparelho.
    /// </summary>
    internal static class Diag
    {
        public static void W(object message)
        {
            // Caminho rapido: se o log de sessao / pairing trace esta desligado E nao ha
            // depurador anexado, nao ha para onde escrever -- evita custo em caminhos quentes
            // (sao ~259 pontos de log, varios dentro do processamento de mensagens).
            bool logAtivo;
            try { logAtivo = SessionLogger.Instance.ShouldCaptureDiag; } catch { logAtivo = false; }
            bool depurador = System.Diagnostics.Debugger.IsAttached;
            if (!logAtivo && !depurador) return;

            var text = message?.ToString() ?? string.Empty;
            if (depurador) System.Diagnostics.Debug.WriteLine(text);
            if (logAtivo) { try { SessionLogger.Instance.Info(text); } catch { } }
        }

        /// <summary>Always visible on-device (pairing/QR). Prefer for milestones.</summary>
        public static void Always(object message)
        {
            var text = message?.ToString() ?? string.Empty;
            try { SessionLogger.Instance.WriteAlways(text); } catch { }
        }
    }
}
