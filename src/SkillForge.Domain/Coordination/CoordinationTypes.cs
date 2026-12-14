namespace SkillForge.Domain.Coordination;

public enum ProviderKind
{
    Codex,
    ClaudeCode,
    GeminiCli,
    Fake,
}

public enum AgentRole
{
    Planner,
    Developer,
    Critic,
}

public enum CoordinationMode
{
    Discuss,
    Review,
    Develop,
    Challenge,
    Consensus,
}

public enum ProfileKind
{
    OfflineDemo,
    Personal,
    Corporate,
}

public enum AgentRunStatus
{
    Completed,
    TimedOut,
    Cancelled,
    Failed,
    QuotaExceeded,
    NotInstalled,
    OutputTooLarge,
    InvalidOutput,
    Declined,
    Blocked,
}

public enum RunOutcome
{
    Completed,
    Blocked,
    Failed,
    Cancelled,
    NeedsPartialConsent,
}
