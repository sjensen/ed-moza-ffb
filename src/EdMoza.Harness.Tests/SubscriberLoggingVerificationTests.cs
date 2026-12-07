using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using EdMoza.Harness.Engine;
using EdMoza.Harness.Models;
using EdMoza.Harness.Diagnostics;

namespace EdMoza.Harness.Tests
{
    public class SubscriberLoggingVerificationTests
    {
        [Fact]
        public void SubscriberException_SurfacesToStderrAndBridgeLog()
        {
            // --- SETUP ---
            var engine = new EffectEngine();
            
            // 1. Setup stderr capture
            using var stderrWriter = new StringWriter();
            var originalError = Console.Error;
            Console.SetError(stderrWriter);

            // 2. Setup Bridge Log capture (FileLogSink)
            // We can't easily instantiate FileLogSink because it's internal or has specific requirements,
            // but looking at FileLogSinkAndRetryTests.cs, it's public.
            string tmpLogPath = Path.GetTempFileName();
            var fileLogSink = new FileLogSink(tmpLogPath);
            
            // MainViewModel.cs:415-416 wires:
            // ErrorHandler = (ex,sig) => EmitLogLine($"FFB-WRITE-FAIL on {sig.Operation} '{sig.EffectName}' block#{sig.EffectBlock}: {ex.Message}")
            // To test this without full MainViewModel, we simulate the ErrorHandler's logic.
            engine.ErrorHandler = (ex, sig) => {
                string logLine = $"FFB-WRITE-FAIL on {sig.Operation} '{sig.EffectName}' block#{sig.EffectBlock}: {ex.Message}";
                fileLogSink.Write(logLine, "error");
            };

            // 3. Create a throwing subscriber
            bool subscriberCalled = false;
            engine.Subscribe((sig) => {
                subscriberCalled = true;
                throw new Exception("Simulated Subscriber Failure");
            });

            // --- EXECUTE ---
            try
            {
                // Use a real journal event. HullDamage is a synchronous one-shot (FSDJump's
                // kick is now 3s-deferred in v3.6, which would defer the throwing emit off
                // the calling thread and break this synchronous surfacing check).
                engine.HandleJournalEvent("HullDamage");
            }
            catch (Exception)
            {
                // EffectEngine swallows via ReportSubscriberError
            }

            // --- VERIFY ---
            
            // Reset stderr
            Console.SetError(originalError);

            // A. Verify Stderr output
            string stderrOutput = stderrWriter.ToString();
            // Format: "[FFB:emit] subscriber threw on register 'FSDJump' (cmd 603, journal:FSDJump): System.Exception: Simulated Subscriber Failure"
            Assert.Contains("[FFB:emit] subscriber threw on", stderrOutput);
            Assert.Contains("HullDamage", stderrOutput);
            Assert.Contains("Simulated Subscriber Failure", stderrOutput);

            // B. Verify Bridge Log output
            string bridgeLogContent = File.ReadAllText(tmpLogPath);
            
            // Target format: FFB-WRITE-FAIL on {Operation} '{EffectName}' block#{EffectBlock}: {ex.Message}
            Assert.Contains("FFB-WRITE-FAIL on", bridgeLogContent);
            Assert.Contains("'HullDamage'", bridgeLogContent);
            Assert.Contains("Simulated Subscriber Failure", bridgeLogContent);

            // Cleanup
            // if (File.Exists(tmpLogPath)) File.Delete(tmpLogPath);
            
            Assert.True(subscriberCalled, "Subscriber was never called.");
        }
    }
}
