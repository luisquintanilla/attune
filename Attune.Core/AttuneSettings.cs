using Microsoft.Extensions.Configuration;

namespace Attune.Core;

public sealed record AttuneSettings(Uri Endpoint, string SystemDeployment, string JudgeDeployment)
{
    public static AttuneSettings Load(string userSecretsId)
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddUserSecrets(userSecretsId)
            .Build();

        string endpoint = Required(configuration, "AzureOpenAI:Endpoint");
        string systemDeployment = Required(configuration, "AzureOpenAI:SystemDeployment");
        string judgeDeployment = Required(configuration, "AzureOpenAI:JudgeDeployment");

        return new AttuneSettings(new Uri(endpoint), systemDeployment, judgeDeployment);
    }

    private static string Required(IConfiguration configuration, string key) =>
        string.IsNullOrWhiteSpace(configuration[key])
            ? throw new InvalidOperationException($"Missing user-secret '{key}'.")
            : configuration[key]!;
}
