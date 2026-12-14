using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace ModernRadar.Tests;

internal sealed class TestConfiguration : IConfiguration
{
    private readonly Dictionary<string, string?> _values;

    public TestConfiguration(IDictionary<string, string?> values)
    {
        _values = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
    }

    public string? this[string key]
    {
        get => _values.TryGetValue(key, out string? value) ? value : null;
        set => _values[key] = value;
    }

    public IEnumerable<IConfigurationSection> GetChildren() => Array.Empty<IConfigurationSection>();

    public IChangeToken GetReloadToken() => new CancellationChangeToken(CancellationToken.None);

    public IConfigurationSection GetSection(string key) => new TestConfigurationSection(this, key);

    private sealed class TestConfigurationSection : IConfigurationSection
    {
        private readonly TestConfiguration _root;

        public TestConfigurationSection(TestConfiguration root, string path)
        {
            _root = root;
            Path = path;
            int colon = path.LastIndexOf(':');
            Key = colon >= 0 ? path[(colon + 1)..] : path;
        }

        public string? this[string key]
        {
            get => _root[$"{Path}:{key}"];
            set => _root[$"{Path}:{key}"] = value;
        }

        public string Key { get; }
        public string Path { get; }
        public string? Value
        {
            get => _root[Path];
            set => _root[Path] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => Array.Empty<IConfigurationSection>();
        public IChangeToken GetReloadToken() => _root.GetReloadToken();
        public IConfigurationSection GetSection(string key) => new TestConfigurationSection(_root, $"{Path}:{key}");
    }
}
