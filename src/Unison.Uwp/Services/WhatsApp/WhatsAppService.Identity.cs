namespace Unison.Uwp.Services.WhatsApp
{
    public partial class WhatsAppService
    {
        public string ResolveDisplayName(string jid, string context = null) =>
            _displayNames.Resolve(jid, context);

        public string GetCanonicalJid(string jid) => JidAlias.GetCanonicalJid(jid);
    }
}
