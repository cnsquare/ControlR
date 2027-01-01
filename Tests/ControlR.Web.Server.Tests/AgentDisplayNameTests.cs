using ControlR.Libraries.Api.Contracts.Settings;

namespace ControlR.Web.Server.Tests;

public class AgentDisplayNameTests
{
  [Theory]
  [InlineData("EnkrOma Support")]
  [InlineData("Acme-Remote 2.0")]
  [InlineData("agent_1")]
  [InlineData("")]
  [InlineData(null)]
  public void GetAgentDisplayNameError_AcceptableName_IsNull(string? name)
  {
    Assert.Null(TenantSettingDefinitions.GetAgentDisplayNameError(name));
  }

  [Theory]
  [InlineData("name\" & calc & \"")]
  [InlineData("a|b")]
  [InlineData("a;b")]
  [InlineData("a%PATH%")]
  [InlineData("$(whoami)")]
  [InlineData("a`b")]
  [InlineData("line\nbreak")]
  [InlineData("-flag")]
  [InlineData("Agènt")]
  public void GetAgentDisplayNameError_UnsafeName_IsRefused(string name)
  {
    Assert.NotNull(TenantSettingDefinitions.GetAgentDisplayNameError(name));
  }

  [Fact]
  public void GetAgentDisplayNameError_TooLong_IsRefused()
  {
    Assert.NotNull(TenantSettingDefinitions.GetAgentDisplayNameError(new string('a', 61)));
    Assert.Null(TenantSettingDefinitions.GetAgentDisplayNameError(new string('a', 60)));
  }
}
