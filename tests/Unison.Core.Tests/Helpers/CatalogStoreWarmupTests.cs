using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Persistence;
using Xunit;

namespace Unison.Core.Tests.Helpers
{
    public class CatalogStoreWarmupTests
    {
        [Fact]
        public async Task Warms_every_store_and_the_chat_cache()
        {
            var calls = new List<string>();
            var warmup = new CatalogStoreWarmup(
                WarmRecorder.Create<IPersonStore>("person", calls),
                WarmRecorder.Create<IGroupRosterStore>("roster", calls),
                WarmRecorder.Create<IChatStore>("chat", calls));

            await warmup.StartAsync();

            Assert.Contains("person.InitializeAsync", calls);
            Assert.Contains("roster.InitializeAsync", calls);
            Assert.True(calls.IndexOf("chat.InitializeAsync") < calls.IndexOf("chat.WarmAsync"));
        }

        [Fact]
        public async Task One_failing_store_does_not_stop_the_others()
        {
            var calls = new List<string>();
            var warmup = new CatalogStoreWarmup(
                WarmRecorder.Create<IPersonStore>("person", calls, fail: true),
                WarmRecorder.Create<IGroupRosterStore>("roster", calls),
                WarmRecorder.Create<IChatStore>("chat", calls));

            await warmup.StartAsync();

            Assert.Contains("roster.InitializeAsync", calls);
            Assert.Contains("chat.WarmAsync", calls);
        }

        public class WarmRecorder : DispatchProxy
        {
            private string _name;
            private List<string> _calls;
            private bool _fail;

            public static T Create<T>(string name, List<string> calls, bool fail = false) where T : class
            {
                T proxy = Create<T, WarmRecorder>();
                var recorder = (WarmRecorder)(object)proxy;
                recorder._name = name;
                recorder._calls = calls;
                recorder._fail = fail;
                return proxy;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                lock (_calls)
                {
                    _calls.Add(_name + "." + targetMethod?.Name);
                }

                return _fail
                    ? Task.FromException(new InvalidOperationException("boom"))
                    : Task.CompletedTask;
            }
        }
    }
}
