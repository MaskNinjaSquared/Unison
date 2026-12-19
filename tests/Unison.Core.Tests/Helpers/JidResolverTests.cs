using System;
using Unison.Core.State;
using Unison.WhatsAppClient.Helpers;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class JidResolverTests
    {
        private readonly JidAliasTable _aliases = new JidAliasTable();

        [Fact]
        public void Alias_lookup_normalizes_the_jid()
        {
            _aliases.Add("123@lid", "5511999999999@s.whatsapp.net");
            var resolver = new JidResolver(_aliases);

            Assert.True(resolver.TryGetAlias(" 123@LID ", out string alias));
            Assert.Equal("5511999999999@s.whatsapp.net", alias);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Blank_jid_has_no_alias(string jid)
        {
            var resolver = new JidResolver(_aliases);

            Assert.False(resolver.TryGetAlias(jid, out string alias));
            Assert.Null(alias);
        }

        [Fact]
        public void Rejects_a_missing_alias_table()
        {
            Assert.Throws<ArgumentNullException>(() => new JidResolver(null));
        }
    }
}
