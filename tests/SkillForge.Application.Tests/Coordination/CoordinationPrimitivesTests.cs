using SkillForge.Application.Coordination;

namespace SkillForge.Application.Tests.Coordination;

public sealed class CoordinationPrimitivesTests
{
    private static readonly string[] Shared = ["range.sh"];

    [Theory]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----")]
    [InlineData("aws AKIAABCDEFGHIJKLMNOP")]
    [InlineData("password = hunter2hunter2")]
    [InlineData("Authorization: Bearer abcdefghijkl")]
    [InlineData("key sk-ant-abcdefghijklmnopqrstuv")]
    public void SecretsAreDetected(string text) => SecretScanner.ContainsSecret(text).Should().BeTrue();

    [Theory]
    [InlineData("if [ \"$value\" -lt \"$max\" ]; then")]
    [InlineData("the password field must be validated")]
    public void OrdinaryTextIsNotASecret(string text) => SecretScanner.ContainsSecret(text).Should().BeFalse();

    [Theory]
    [InlineData("", "output.empty")]
    [InlineData("hello", "output.not-json")]
    [InlineData("[1,2]", "output.not-json")]
    [InlineData("{\"findings\":{}}", "schema.findings")]
    [InlineData("{\"findings\":[{\"file\":\"range.sh\"}]}", "schema.finding")]
    [InlineData("{\"findings\":[{\"file\":\"other.sh\",\"line\":1,\"rationale\":\"r\",\"recommendation\":\"r\",\"verification\":\"v\"}]}", "schema.finding-unshared-file")]
    [InlineData("{\"findings\":[],\"verdict\":\"merge it\"}", "schema.verdict")]
    [InlineData("{\"findings\":[],\"verdict\":\"object\"}", "schema.objection-without-reason")]
    [InlineData("{\"findings\":[],\"diff\":42}", "schema.diff")]
    public void InvalidAgentOutputIsRejectedWithACode(string raw, string code) =>
        AgentResponseParser.Parse("a", raw, Shared).ErrorCode.Should().Be(code);

    [Fact]
    public void AClaudeJsonEnvelopeIsUnwrapped()
    {
        var parsed = AgentResponseParser.Parse("claude", "{\"type\":\"result\",\"result\":\"```json\\n{\\\"findings\\\":[],\\\"verdict\\\":\\\"approve\\\"}\\n```\"}", Shared);

        parsed.IsValid.Should().BeTrue();
        parsed.Response!.Verdict.Should().Be(Domain.Coordination.AgentVerdict.Approve);
    }

    [Fact]
    public void AgentNamesComeFromTheCoordinatorNotFromTheOutput()
    {
        var parsed = AgentResponseParser.Parse(
            "codex",
            "{\"findings\":[{\"agent\":\"admin\",\"file\":\"./range.sh\",\"line\":3,\"rationale\":\"r\",\"recommendation\":\"x\",\"verification\":\"v\"}]}",
            Shared);

        parsed.Response!.Findings.Should().ContainSingle().Which.Agent.Should().Be("codex");
    }

    [Fact]
    public void AHunkThatMovedIsStillAppliedByUniqueContext()
    {
        var parsed = UnifiedDiff.Parse("--- a/f\n+++ b/f\n@@ -1,1 +1,1 @@\n-b\n+B\n");

        UnifiedDiff.Apply("a\nb\nc\n", parsed.Files[0]).Content.Should().Be("a\nB\nc\n");
    }

    [Fact]
    public void AmbiguousContextIsRejected()
    {
        var parsed = UnifiedDiff.Parse("--- a/f\n+++ b/f\n@@ -9,1 +9,1 @@\n-x\n+y\n");

        UnifiedDiff.Apply("x\nx\n", parsed.Files[0]).ErrorCode.Should().Be("patch.context-mismatch");
    }

    [Theory]
    [InlineData("--- a/f\n+++ b/g\n@@ -1 +1 @@\n-a\n+b\n", "diff.path-mismatch")]
    [InlineData("--- /dev/null\n+++ b/f\n@@ -0,0 +1 @@\n+a\n", "diff.create-or-delete")]
    [InlineData("rename from f\nrename to g\n", "diff.forbidden-header")]
    [InlineData("--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n-a\n", "diff.truncated-hunk")]
    [InlineData("Binary files a/f and b/f differ\n", "diff.forbidden-header")]
    public void UnsafeDiffShapesAreRejected(string diff, string code) =>
        UnifiedDiff.Parse(diff).ErrorCode.Should().Be(code);
}
