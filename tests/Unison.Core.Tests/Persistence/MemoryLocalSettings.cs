using System;
using System.Collections.Generic;
using Unison.Core.Contracts;

namespace Unison.Core.Tests.Persistence
{
    internal sealed class MemoryLocalSettings : ILocalSettings
    {
        private readonly Dictionary<string, object> _map =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public event EventHandler<string> SettingSet;

        public T Get<T>(string settingKey)
        {
            object value;
            if (_map.TryGetValue(settingKey, out value) && value is T)
            {
                return (T)value;
            }

            return default(T);
        }

        public void Set<T>(string settingKey, T value)
        {
            _map[settingKey] = value;
            SettingSet?.Invoke(this, settingKey);
        }

        public bool ContainsKey(string settingKey) => _map.ContainsKey(settingKey);

        public void Remove(string settingKey) => _map.Remove(settingKey);
    }
}
