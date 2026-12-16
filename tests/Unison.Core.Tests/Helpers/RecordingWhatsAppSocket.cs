using System;
using System.Collections.Generic;
using System.Reflection;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>
    /// IWhatsAppSocket that records every call. Property getters answer from
    /// <see cref="Answers"/> (by name, e.g. "IsConnected"), otherwise the default value.
    /// </summary>
    public class RecordingWhatsAppSocket : DispatchProxy
    {
        public sealed class Call
        {
            public string Name { get; set; }
            public object[] Args { get; set; }
        }

        public List<Call> Calls { get; } = new List<Call>();

        public Dictionary<string, object> Answers { get; } = new Dictionary<string, object>();

        public static IWhatsAppSocket Create(out RecordingWhatsAppSocket recorder)
        {
            IWhatsAppSocket proxy = Create<IWhatsAppSocket, RecordingWhatsAppSocket>();
            recorder = (RecordingWhatsAppSocket)(object)proxy;
            return proxy;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name.StartsWith("get_", StringComparison.Ordinal) &&
                Answers.TryGetValue(targetMethod.Name.Substring(4), out object answer))
            {
                return answer;
            }

            Calls.Add(new Call { Name = targetMethod.Name, Args = args });
            Type type = targetMethod.ReturnType;
            return type.IsValueType && type != typeof(void) ? Activator.CreateInstance(type) : null;
        }
    }
}
