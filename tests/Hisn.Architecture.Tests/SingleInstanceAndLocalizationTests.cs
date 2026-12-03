using System.IO;
using System.Threading;
using System.Windows.Markup;
using System.Xml;
using Xunit;

namespace Hisn.Architecture.Tests;

public class SingleInstanceAndLocalizationTests
{
    [Theory]
    [InlineData("Strings.ar.xaml", "TrayOpen", "فتح الحصن")]
    [InlineData("Strings.ar.xaml", "TrayExit", "خروج")]
    [InlineData("Strings.ar.xaml", "TrayTooltip", "حِصْن — حماية متينة")]
    [InlineData("Strings.en.xaml", "TrayOpen", "Open Hisn")]
    [InlineData("Strings.en.xaml", "TrayExit", "Exit")]
    [InlineData("Strings.en.xaml", "TrayTooltip", "Hisn — Active Shield")]
    public void Localization_ContainsExpectedTrayKeys(string fileName, string key, string expectedValue)
    {
        var basePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Resources", fileName));
        Assert.True(File.Exists(basePath), $"Resource dictionary file not found: {basePath}");

        var doc = new XmlDocument();
        doc.Load(basePath);

        var nsmgr = new XmlNamespaceManager(doc.NameTable);
        nsmgr.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        nsmgr.AddNamespace("sys", "clr-namespace:System;assembly=mscorlib");

        var node = doc.SelectSingleNode($"//sys:String[@x:Key='{key}']", nsmgr);
        Assert.NotNull(node);
        Assert.Equal(expectedValue, node.InnerText.Trim());
    }

    [Fact]
    public void Localization_ArabicAndEnglishDictionaries_HaveIdenticalKeys()
    {
        var arPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Resources/Strings.ar.xaml"));
        var enPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Resources/Strings.en.xaml"));

        Assert.True(File.Exists(arPath));
        Assert.True(File.Exists(enPath));

        var docAr = new XmlDocument();
        docAr.Load(arPath);
        var docEn = new XmlDocument();
        docEn.Load(enPath);

        var nsmgr = new XmlNamespaceManager(docAr.NameTable);
        nsmgr.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        nsmgr.AddNamespace("sys", "clr-namespace:System;assembly=mscorlib");

        var nsmgrEn = new XmlNamespaceManager(docEn.NameTable);
        nsmgrEn.AddNamespace("x", "http://schemas.microsoft.com/winfx/2006/xaml");
        nsmgrEn.AddNamespace("sys", "clr-namespace:System;assembly=mscorlib");

        var arNodes = docAr.SelectNodes("//sys:String/@x:Key", nsmgr);
        Assert.NotNull(arNodes);
        var arKeys = arNodes.Cast<XmlAttribute>()
            .Select(a => a.Value)
            .OrderBy(k => k)
            .ToList();

        var enNodes = docEn.SelectNodes("//sys:String/@x:Key", nsmgrEn);
        Assert.NotNull(enNodes);
        var enKeys = enNodes.Cast<XmlAttribute>()
            .Select(a => a.Value)
            .OrderBy(k => k)
            .ToList();

        Assert.NotEmpty(arKeys);
        Assert.Equal(arKeys, enKeys);
    }

    [Fact]
    public void SingleInstance_NamedMutexAndEventWaitHandle_CanSignalAndAcquire()
    {
        const string testMutexName = @"Local\HisnUI_SingleInstance_TestMutex";
        const string testEventName = @"Local\HisnUI_Activation_TestEvent";

        using var primaryMutex = new Mutex(true, testMutexName, out bool createdNew);
        Assert.True(createdNew, "Primary instance should successfully acquire the test mutex.");

        using var primaryEvent = new EventWaitHandle(false, EventResetMode.AutoReset, testEventName);

        // Simulate secondary instance
        using var secondaryMutex = new Mutex(true, testMutexName, out bool secondaryCreatedNew);
        Assert.False(secondaryCreatedNew, "Secondary instance must detect existing mutex ownership.");

        // Simulate signaling primary from secondary
        using var openedEvent = EventWaitHandle.OpenExisting(testEventName);
        Assert.True(openedEvent.Set(), "Secondary instance should successfully signal activation event.");

        // Verify primary instance received the signal
        bool signaled = primaryEvent.WaitOne(TimeSpan.FromSeconds(2));
        Assert.True(signaled, "Primary instance must receive signaled activation event.");

        primaryMutex.ReleaseMutex();
    }

    [Fact]
    public void SingleInstance_ThreadPoolWaitHandle_ExecutesCallbackUponSignal()
    {
        const string testWaitEventName = @"Local\HisnUI_ThreadPool_TestEvent";
        using var waitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, testWaitEventName);

        using var callbackFired = new ManualResetEventSlim(false);

        var registeredWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            waitEvent,
            (_, timedOut) =>
            {
                if (!timedOut)
                {
                    callbackFired.Set();
                }
            },
            null,
            Timeout.Infinite,
            true);

        try
        {
            using var signalingEvent = EventWaitHandle.OpenExisting(testWaitEventName);
            signalingEvent.Set();

            bool fired = callbackFired.Wait(TimeSpan.FromSeconds(2));
            Assert.True(fired, "Registered wait handle callback should execute when activation event is signaled.");
        }
        finally
        {
            registeredWaitHandle.Unregister(null);
        }
    }

    [Fact]
    public void NotifyIcon_MultipleDispose_DoesNotThrow()
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                var trayIcon = new Wpf.Ui.Tray.Controls.NotifyIcon();
                trayIcon.Dispose();
                trayIcon.Dispose();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(exception);
    }
}
