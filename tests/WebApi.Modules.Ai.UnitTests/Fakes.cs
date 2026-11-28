using System.Reflection;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;

namespace soft.square.net.WebApi.Modules.Ai.UnitTests;

/// <summary>Builders for the aggregates, with the ids a database would give them.</summary>
public static class Fakes
{
    public static AiProvider Ollama(int id, bool enabled = true) =>
        WithId(AiProvider.Create("u1", "Lab GPU", ProviderKinds.Ollama, "http://gpu:11434/", null, "qwen3:14b", null, enabled, TestClock.Start), id);

    public static AiProvider OpenAi(int id, bool enabled = true, bool withKey = true)
    {
        var provider = WithId(AiProvider.Create("u1", "OpenAI", ProviderKinds.OpenAi, null, "eu", "gpt-4.1-mini", "gpt-4.1", enabled, TestClock.Start), id);
        if (withKey) provider.SetSecret("protected", "sk-test-1234567890", TestClock.Start);
        return provider;
    }

    public static T WithId<T>(T entity, int id) where T : class
    {
        typeof(EntityBase<int>).GetProperty(nameof(EntityBase<int>.Id), BindingFlags.Public | BindingFlags.Instance)!
            .SetValue(entity, id);
        return entity;
    }
}
