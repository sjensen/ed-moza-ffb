// t_1613ac09: a [Fact] that only holds on Windows, reported as SKIPPED (with the
// reason) everywhere else instead of being silently green.
//
// The card's minor finding: the six existing guard tests are all in-process, and
// on this Linux host a SECOND PROCESS holding the same named Mutex reports
// createdNew=true (no cross-process exclusion), so the contract cannot be proven
// there. Production is win-x64. Marking the test Windows-only keeps the contract
// verified on the platform that ships it and honest about the other.

using System;
using Xunit;

namespace EdMoza.AvaloniaUI.Tests;

/// <summary>A fact that runs only on Windows; elsewhere it is SKIPPED with a reason.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows-only: the named-Mutex single-instance contract is verified on Windows " +
                   "(on this host a second process does not see the held mutex — see t_1613ac09).";
        }
    }
}
