using Microsoft.Extensions.Configuration;

namespace Attune.Core;

public sealed record AttuneSettings(
    Uri Endpoint,
    string SystemDeployment,
    string JudgeDeployment,
    IReadOnlyList<string> SystemDeployments)
{
    public static AttuneSettings Load(string userSecretsId)
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddUserSecrets(userSecretsId)
            .Build();

        string endpoint = Required(configuration, "AzureOpenAI:Endpoint");
        string systemDeployment = Required(configuration, "AzureOpenAI:SystemDeployment");
        string judgeDeployment = Required(configuration, "AzureOpenAI:JudgeDeployment");

        // Optional model search space: comma-separated deployment names. Falls back to the single
        // SystemDeployment when unset, so existing single-model secrets keep working.
        IReadOnlyList<string> deployments = ParseDeployments(
            configuration["AzureOpenAI:SystemDeployments"], systemDeployment);

        return new AttuneSettings(new Uri(endpoint), systemDeployment, judgeDeployment, deployments);
    }

    private static IReadOnlyList<string> ParseDeployments(string? csv, string fallback)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return [fallback];
        }

        List<string> list = [.. csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        return list.Count > 0 ? list : [fallback];
    }

    private static string Required(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key])
            ? throw new InvalidOperationException($"Missing user-secret '{key}'.")
            : configuration[key]!;
}
