namespace Unison.WhatsAppClient.Connection
{
    public partial class ConnectionHost
    {
        public string ResolveDisplayName(string jid, string context = null) =>
            _displayNames.Resolve(jid, context);

        public string GetCanonicalJid(string jid) => JidAlias.GetCanonicalJid(jid);
    }
}
