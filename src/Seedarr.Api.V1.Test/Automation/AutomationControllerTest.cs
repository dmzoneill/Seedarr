using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Automation;
using NzbDrone.Core.Torrents;
using NzbDrone.SignalR;
using Seedarr.Api.V1.Automation;

namespace Seedarr.Api.V1.Test.Automation;

[TestFixture]
public class AutomationControllerTest
{
    private IAutomationService _automationService;
    private IAutomationMarketplaceService _marketplaceService;
    private ITorrentService _torrentService;
    private IBroadcastSignalRMessage _signalRBroadcaster;
    private AutomationController _controller;

    [SetUp]
    public void SetUp()
    {
        _automationService = Substitute.For<IAutomationService>();
        _marketplaceService = Substitute.For<IAutomationMarketplaceService>();
        _torrentService = Substitute.For<ITorrentService>();
        _signalRBroadcaster = Substitute.For<IBroadcastSignalRMessage>();
        _controller = new AutomationController(_automationService, _marketplaceService, _torrentService, _signalRBroadcaster);
    }

    [Test]
    public void Update_with_id_route_param_and_valid_existing_script_returns_ok()
    {
        var existing = new AutomationScript
        {
            Id = 1,
            Name = "Existing Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Test"
        };
        _automationService.Get(1).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        var resource = new AutomationScriptResource
        {
            Id = 1,
            Name = "Updated Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Updated"
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var returned = okResult.Value as AutomationScriptResource;
        Assert.That(returned, Is.Not.Null);
        Assert.That(returned.Id, Is.EqualTo(1));
        Assert.That(returned.Name, Is.EqualTo("Updated Script"));
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(s => s.Id == 1 && s.Name == "Updated Script"));
    }

    [Test]
    public void Update_with_id_route_param_when_resource_id_is_zero_assigns_id_and_returns_ok()
    {
        var existing = new AutomationScript
        {
            Id = 10,
            Name = "Existing Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Test"
        };
        _automationService.Get(10).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        var resource = new AutomationScriptResource
        {
            Id = 0,
            Name = "Updated Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Updated"
        };

        var result = _controller.Update(10, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var returned = okResult.Value as AutomationScriptResource;
        Assert.That(returned, Is.Not.Null);
        Assert.That(returned.Id, Is.EqualTo(10));
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(s => s.Id == 10 && s.Name == "Updated Script"));
    }

    [Test]
    public void Update_with_id_route_param_when_script_does_not_exist_returns_not_found()
    {
        _automationService.Get(999).Returns((AutomationScript)null);

        var resource = new AutomationScriptResource
        {
            Id = 999,
            Name = "NonExistent Script"
        };

        var result = _controller.Update(999, resource);

        Assert.That(result.Result, Is.InstanceOf<NotFoundObjectResult>());
        var notFoundResult = (NotFoundObjectResult)result.Result;
        Assert.That(notFoundResult.StatusCode, Is.EqualTo(404));
        Assert.That(notFoundResult.Value, Is.EqualTo("Automation script not found"));
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_with_id_mismatch_returns_bad_request()
    {
        var resource = new AutomationScriptResource
        {
            Id = 2,
            Name = "Mismatched Script"
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.StatusCode, Is.EqualTo(400));
        Assert.That(badRequest.Value, Does.Contain("ID mismatch"));
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_without_route_id_with_valid_existing_script_returns_ok()
    {
        var existing = new AutomationScript
        {
            Id = 5,
            Name = "Existing Script"
        };
        _automationService.Get(5).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        var resource = new AutomationScriptResource
        {
            Id = 5,
            Name = "Updated Without Route ID"
        };

        var body = JsonSerializer.SerializeToElement(new { id = resource.Id, name = resource.Name });
        var result = _controller.Update(body);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(s => s.Id == 5));
    }

    [Test]
    public void Update_without_route_id_when_script_does_not_exist_returns_not_found()
    {
        _automationService.Get(999).Returns((AutomationScript)null);

        var resource = new AutomationScriptResource
        {
            Id = 999,
            Name = "NonExistent Script"
        };

        var body = JsonSerializer.SerializeToElement(new { id = resource.Id, name = resource.Name });
        var result = _controller.Update(body);

        Assert.That(result.Result, Is.InstanceOf<NotFoundObjectResult>());
        var notFoundResult = (NotFoundObjectResult)result.Result;
        Assert.That(notFoundResult.StatusCode, Is.EqualTo(404));
        Assert.That(notFoundResult.Value, Is.EqualTo("Automation script not found"));
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_with_null_resource_returns_bad_request()
    {
        var result = _controller.Update(1, null!);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_with_empty_name_returns_bad_request()
    {
        var existing = new AutomationScript
        {
            Id = 1,
            Name = "Existing Script"
        };
        _automationService.Get(1).Returns(existing);

        var resource = new AutomationScriptResource
        {
            Id = 1,
            Name = "   "
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("Script name is required."));
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_with_partial_json_body_preserves_omitted_fields()
    {
        var createdAt = new DateTime(2020, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var existing = new AutomationScript
        {
            Id = 1,
            Name = "Original",
            Trigger = AutomationTrigger.TorrentCompleted,
            Language = AutomationLanguage.JavaScript,
            Code = "console.log('keep');",
            IsEnabled = true,
            TargetCategories = new List<string> { "movies" },
            TargetTagIds = new List<int> { 42 },
            CreatedAt = createdAt,
            LastExecutionStatus = "Success",
        };
        _automationService.Get(1).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        using var document = JsonDocument.Parse("{\"id\":1,\"name\":\"Renamed only\"}");
        var result = _controller.Update(document.RootElement, 1);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(script =>
            script.Id == 1
            && script.Name == "Renamed only"
            && script.Code == "console.log('keep');"
            && script.Trigger == AutomationTrigger.TorrentCompleted
            && script.Language == AutomationLanguage.JavaScript
            && script.IsEnabled
            && script.TargetCategories.Count == 1
            && script.TargetCategories[0] == "movies"
            && script.TargetTagIds.Count == 1
            && script.TargetTagIds[0] == 42
            && script.CreatedAt == createdAt
            && script.LastExecutionStatus == "Success"));
    }

    [Test]
    public void Update_with_list_preview_lastExecutionLog_does_not_persist_truncation()
    {
        var fullLog = new string('x', AutomationController.MaxListLogPreviewCharacters + 200);
        var truncatedPreview = string.Concat(fullLog.AsSpan(0, AutomationController.MaxListLogPreviewCharacters), "...");
        var existing = new AutomationScript
        {
            Id = 1,
            Name = "Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Test",
            LastExecutionLog = fullLog,
            LastExecutionStatus = "Success",
        };
        _automationService.Get(1).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        var json = JsonSerializer.Serialize(new
        {
            id = 1,
            name = "Renamed",
            lastExecutionLog = truncatedPreview,
            lastExecutionStatus = "Failed",
        });
        using var document = JsonDocument.Parse(json);
        var result = _controller.Update(document.RootElement, 1);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(script =>
            script.Name == "Renamed"
            && script.LastExecutionLog == fullLog
            && script.LastExecutionStatus == "Success"));
    }

    [Test]
    public void Update_with_full_resource_body_preserves_existing_lastExecutionLog()
    {
        var fullLog = new string('y', AutomationController.MaxListLogPreviewCharacters + 50);
        var truncatedPreview = string.Concat(fullLog.AsSpan(0, AutomationController.MaxListLogPreviewCharacters), "...");
        var existing = new AutomationScript
        {
            Id = 2,
            Name = "Script",
            Language = AutomationLanguage.Yaml,
            Code = "name: Test",
            LastExecutionLog = fullLog,
        };
        _automationService.Get(2).Returns(existing);
        _automationService.Update(Arg.Any<AutomationScript>()).Returns(callInfo => callInfo.Arg<AutomationScript>());

        var resource = new AutomationScriptResource
        {
            Id = 2,
            Name = "Updated",
            Language = AutomationLanguage.Yaml,
            Code = "name: Updated",
            LastExecutionLog = truncatedPreview,
        };

        var result = _controller.Update(2, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _automationService.Received(1).Update(Arg.Is<AutomationScript>(script =>
            script.LastExecutionLog == fullLog && script.Name == "Updated"));
    }

    [Test]
    public void Delete_returns_NotFound_when_script_does_not_exist()
    {
        _automationService.Get(999).Returns((AutomationScript)null);

        var result = _controller.Delete(999);

        Assert.That(result, Is.InstanceOf<NotFoundResult>());
        _automationService.DidNotReceive().Delete(Arg.Any<int>());
    }

    [Test]
    public void Delete_returns_ok_and_deletes_when_script_exists()
    {
        _automationService.Get(1).Returns(new AutomationScript { Id = 1, Name = "Script" });

        var result = _controller.Delete(1);

        Assert.That(result, Is.InstanceOf<OkResult>());
        _automationService.Received(1).Delete(1);
    }

    [Test]
    public void Run_with_missing_script_id_returns_not_found()
    {
        _automationService.Get(999999).Returns((AutomationScript)null);

        var result = _controller.Run(999999);

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
        _automationService.DidNotReceive().ExecuteScript(Arg.Any<int>(), Arg.Any<int?>());
        _signalRBroadcaster.DidNotReceive().BroadcastMessage(Arg.Any<SignalRMessage>());
    }

    [Test]
    public void Run_with_disabled_script_returns_conflict()
    {
        _automationService.Get(1).Returns(new AutomationScript { Id = 1, Name = "Script", IsEnabled = false });

        var result = _controller.Run(1);

        Assert.That(result.Result, Is.InstanceOf<ConflictObjectResult>());
        _automationService.DidNotReceive().ExecuteScript(Arg.Any<int>(), Arg.Any<int?>());
        _signalRBroadcaster.DidNotReceive().BroadcastMessage(Arg.Any<SignalRMessage>());
    }

    [Test]
    public void Run_with_missing_torrent_id_returns_not_found()
    {
        _automationService.Get(1).Returns(new AutomationScript { Id = 1, Name = "Script" });
        _torrentService.Get(99999).Returns((Torrent)null);

        var result = _controller.Run(1, 99999);

        Assert.That(result.Result, Is.InstanceOf<NotFoundObjectResult>());
        _automationService.DidNotReceive().ExecuteScript(Arg.Any<int>(), Arg.Any<int?>());
    }

    [Test]
    public void Test_with_missing_torrent_id_returns_not_found()
    {
        _torrentService.Get(99999).Returns((Torrent)null);

        var result = _controller.Test(new AutomationTestRequestResource
        {
            Script = new AutomationScriptResource { Name = "Test", Code = "console.log(1);" },
            TorrentId = 99999,
        });

        Assert.That(result.Result, Is.InstanceOf<NotFoundObjectResult>());
        _automationService.DidNotReceive().TestScript(
            Arg.Any<AutomationScript>(),
            Arg.Any<int?>(),
            Arg.Any<Dictionary<string, object>>());
    }

    [Test]
    public void Run_broadcasts_slim_AutomationExecuted_without_nested_result()
    {
        var fullLog = new string('l', AutomationController.MaxListLogPreviewCharacters + 100);
        var execution = new AutomationExecutionResult
        {
            Success = true,
            ExecutionTimeMs = 42,
            OutputLog = fullLog,
        };
        _automationService.Get(3).Returns(new AutomationScript { Id = 3, Name = "Script", IsEnabled = true });
        _automationService.ExecuteScript(3, null).Returns(execution);

        SignalRMessage? broadcast = null;
        _signalRBroadcaster
            .When(x => x.BroadcastMessage(Arg.Any<SignalRMessage>()))
            .Do(call => broadcast = call.Arg<SignalRMessage>());

        var result = _controller.Run(3);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(broadcast, Is.Not.Null);
        Assert.That(broadcast!.Name, Is.EqualTo("AutomationExecuted"));
        AssertBroadcastBodyHasNoResultProperty(broadcast.Body);
        var outputLog = GetAnonymousBodyProperty<string>(broadcast.Body, "OutputLog");
        Assert.That(outputLog, Is.EqualTo(string.Concat(fullLog.AsSpan(0, AutomationController.MaxListLogPreviewCharacters), "...")));
        var ok = (OkObjectResult)result.Result!;
        Assert.That(((AutomationExecutionResult)ok.Value!).OutputLog, Is.EqualTo(fullLog));
    }

    [Test]
    public void Test_broadcasts_slim_AutomationTriggerEvaluated_without_nested_result()
    {
        var fullLog = new string('t', AutomationController.MaxListLogPreviewCharacters + 50);
        var execution = new AutomationExecutionResult
        {
            Success = false,
            ExecutionTimeMs = 9,
            OutputLog = fullLog,
            Error = "failed",
        };
        _automationService
            .TestScript(Arg.Any<AutomationScript>(), Arg.Any<int?>(), Arg.Any<Dictionary<string, object>>())
            .Returns(execution);

        SignalRMessage? broadcast = null;
        _signalRBroadcaster
            .When(x => x.BroadcastMessage(Arg.Any<SignalRMessage>()))
            .Do(call => broadcast = call.Arg<SignalRMessage>());

        var result = _controller.Test(new AutomationTestRequestResource
        {
            Script = new AutomationScriptResource { Id = 7, Name = "Probe", Trigger = AutomationTrigger.Manual, Code = "x" },
        });

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        Assert.That(broadcast, Is.Not.Null);
        Assert.That(broadcast!.Name, Is.EqualTo("AutomationTriggerEvaluated"));
        AssertBroadcastBodyHasNoResultProperty(broadcast.Body);
        var outputLog = GetAnonymousBodyProperty<string>(broadcast.Body, "OutputLog");
        Assert.That(outputLog, Is.EqualTo(string.Concat(fullLog.AsSpan(0, AutomationController.MaxListLogPreviewCharacters), "...")));
    }

    [Test]
    public void Create_with_unpublished_trigger_returns_bad_request()
    {
        var resource = new AutomationScriptResource
        {
            Name = "quota hunt",
            Trigger = AutomationTrigger.BandwidthQuotaApproaching,
            Language = AutomationLanguage.JavaScript,
            Code = "console.log('never');",
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result!;
        Assert.That(badRequest.Value, Is.EqualTo("Trigger 'BandwidthQuotaApproaching' is not advertised until a publisher exists."));
        _automationService.DidNotReceive().Add(Arg.Any<AutomationScript>());
    }

    [Test]
    public void Update_to_unpublished_trigger_returns_bad_request()
    {
        var existing = new AutomationScript
        {
            Id = 1,
            Name = "Existing Script",
            Trigger = AutomationTrigger.Manual
        };
        _automationService.Get(1).Returns(existing);

        var resource = new AutomationScriptResource
        {
            Id = 1,
            Name = "Existing Script",
            Trigger = AutomationTrigger.BandwidthQuotaApproaching,
            Language = AutomationLanguage.JavaScript,
            Code = "console.log('never');",
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result!;
        Assert.That(badRequest.Value, Is.EqualTo("Trigger 'BandwidthQuotaApproaching' is not advertised until a publisher exists."));
        _automationService.DidNotReceive().Update(Arg.Any<AutomationScript>());
    }

    private static void AssertBroadcastBodyHasNoResultProperty(object body)
    {
        Assert.That(body.GetType().GetProperty("Result", BindingFlags.Public | BindingFlags.Instance), Is.Null);
    }

    private static T? GetAnonymousBodyProperty<T>(object body, string propertyName)
    {
        var property = body.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        Assert.That(property, Is.Not.Null);
        return (T?)property!.GetValue(body);
    }
}
