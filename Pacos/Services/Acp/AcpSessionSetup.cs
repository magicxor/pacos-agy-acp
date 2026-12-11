namespace Pacos.Services.Acp;

/// <summary>
/// Opens an ACP session and pins its mode and its model, neither of which agy takes from
/// settings.json for it: a new session starts in mode <c>default</c> on agy's own default
/// model, whatever <c>agentMode</c> and <c>model</c> say there (verified on agy 1.5.28).
/// </summary>
public static class AcpSessionSetup
{
    /// <summary>
    /// The only mode Pacos runs sessions in: workspace file edits need no review, everything
    /// else follows the permission rules. <c>default</c> would turn every file write into a
    /// permission request (which is denied), and <c>auto</c> approves actions on its own
    /// judgement, outside the workspace included.
    /// </summary>
    public const string AcceptEditsModeId = "accept-edits";

    private const string GeminiApiKeyAuthMethodId = "gemini-api-key";

    // agy's id for the model option; used when session/new does not mark one as such.
    private const string DefaultModelOptionId = "model";

    /// <summary>
    /// Creates the session, switches it to <see cref="AcceptEditsModeId"/> and selects
    /// <paramref name="model"/> (an id or a label from <c>agy models</c>; given either, agy
    /// sets the thinking level that is part of it as well). A session whose mode
    /// cannot be set is never returned, so no prompt can run under a weaker one.
    /// </summary>
    /// <exception cref="AgyModelNotAvailableException">agy does not offer the model.</exception>
    public static async Task<AcpSessionInfo> OpenAsync(
        AcpConnection connection,
        string workingDir,
        string model,
        bool canAuthenticateWithGeminiApiKey,
        CancellationToken cancellationToken)
    {
        var session = await CreateSessionAsync(connection, workingDir, canAuthenticateWithGeminiApiKey, cancellationToken);

        await connection.SetModeAsync(session.SessionId, AcceptEditsModeId, cancellationToken);

        try
        {
            await connection.SetConfigOptionAsync(
                session.SessionId,
                session.ModelOptionId ?? DefaultModelOptionId,
                model,
                cancellationToken);
        }
        catch (AcpException e) when (e.IsInvalidParams)
        {
            throw new AgyModelNotAvailableException(
                $"agy does not offer the model '{model}'. Available: {DescribeModels(session.AvailableModels)}",
                e);
        }

        return session;
    }

    /// <summary>
    /// agy normally runs on the credentials persisted in its state directory, or on the API
    /// key settings.json points it at (see <see cref="AgySecurityPolicyHostedService"/>). With
    /// neither it rejects <c>session/new</c> and expects the client to authenticate; the only
    /// method that works unattended is the API key from its environment.
    /// </summary>
    private static async Task<AcpSessionInfo> CreateSessionAsync(
        AcpConnection connection,
        string workingDir,
        bool canAuthenticateWithGeminiApiKey,
        CancellationToken cancellationToken)
    {
        try
        {
            return await connection.NewSessionAsync(workingDir, cancellationToken);
        }
        catch (AcpException e) when (e.IsAuthenticationRequired && canAuthenticateWithGeminiApiKey)
        {
            await connection.AuthenticateAsync(GeminiApiKeyAuthMethodId, cancellationToken);
            return await connection.NewSessionAsync(workingDir, cancellationToken);
        }
    }

    private static string DescribeModels(IReadOnlyList<AcpModelInfo> models)
    {
        return models.Count == 0
            ? "(agy listed none)"
            : string.Join(", ", models.Select(static model => model.Name is null ? model.ModelId : $"{model.Name} [{model.ModelId}]"));
    }
}
