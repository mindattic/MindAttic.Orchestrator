using Bunit;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Blazor.Tests;

/// <summary>The library's root component under bUnit (M.ORCH-T4183).</summary>
[TestFixture]
public class RoutesTests
{
    [Test]
    public void Routes_renders_nothing_of_its_own_while_no_page_exists()
    {
        using var context = new BunitContext();

        var routes = context.Render<Routes>();

        Assert.That(routes.Markup.Trim(), Is.Empty);
    }
}