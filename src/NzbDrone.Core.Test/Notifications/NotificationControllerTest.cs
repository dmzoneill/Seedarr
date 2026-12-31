using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Authentication;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Notifications;
using NzbDrone.Core.Torrents;
using Seedarr.Api.V1.Notifications;

namespace NzbDrone.Core.Test.Notifications;

[TestFixture]
public class NotificationControllerTest
{
    private INotificationRepository _repository;
    private IWebhookDispatcher _dispatcher;
    private ICustomScriptService _scriptService;
    private INotificationFactory _factory;
    private NotificationController _controller;

    [SetUp]
    public void SetUp()
    {
        _repository = Substitute.For<INotificationRepository>();
        _dispatcher = Substitute.For<IWebhookDispatcher>();
        _scriptService = Substitute.For<ICustomScriptService>();
        _factory = Substitute.For<INotificationFactory>();

        _controller = new NotificationController(
            _repository,
            _dispatcher,
            _scriptService,
            _factory);
    }

    [Test]
    public void Create_with_null_resource_returns_bad_request()
    {
        var result = _controller.Create(null);

        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public void Create_with_no_active_triggers_returns_bad_request()
    {
        var resource = new NotificationResource
        {
            Name = "Discord Channel",
            Implementation = "Discord",
            OnGrab = false,
            OnDownloadComplete = false,
            OnMediaInspected = false,
            OnExtractComplete = false,
            OnSeedGoalReached = false,
            OnTorrentDeleted = false,
            OnHealthIssue = false,
            OnHealthRestored = false,
            OnManualInteractionRequired = false,
            OnApplicationUpdate = false,
            OnBackupComplete = false,
            OnBackupFailed = false,
            Categories = new List<string> { "Movies" },
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("At least one notification trigger must be enabled"));
    }

    [Test]
    public void Create_with_active_trigger_persists_and_returns_ok_with_categories()
    {
        var resource = new NotificationResource
        {
            Name = "Webhook Channel",
            Implementation = "Webhook",
            OnGrab = true,
            Categories = new List<string> { "Movies", "TV" },
            Tags = new List<int> { 1, 2 },
        };

        _repository.Insert(Arg.Any<NotificationDefinition>())
            .Returns(callInfo =>
            {
                var def = callInfo.Arg<NotificationDefinition>();
                def.Id = 42;
                return def;
            });

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var created = (NotificationResource)okResult.Value;

        Assert.That(created.Id, Is.EqualTo(42));
        Assert.That(created.Name, Is.EqualTo("Webhook Channel"));
        Assert.That(created.Categories, Is.EquivalentTo(new[] { "Movies", "TV" }));
        Assert.That(created.Tags, Is.EquivalentTo(new[] { 1, 2 }));

        _repository.Received(1).Insert(Arg.Is<NotificationDefinition>(d =>
            d.Name == "Webhook Channel" &&
            d.Categories.Contains("Movies") &&
            d.Categories.Contains("TV") &&
            d.Tags.Contains(1) &&
            d.Tags.Contains(2)));
    }

    [Test]
    public void ToResource_masks_password_in_email_settings()
    {
        var definition = new NotificationDefinition
        {
            Id = 1,
            Name = "My Email",
            Implementation = "Email",
            Settings = "{\"server\":\"smtp.mail.com\",\"port\":587,\"username\":\"user@mail.com\",\"password\":\"SuperSecret123\",\"recipient\":\"to@mail.com\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        Assert.That(doc.RootElement.GetProperty("password").GetString(), Is.EqualTo(NotificationController.PasswordMask));
        Assert.That(doc.RootElement.GetProperty("username").GetString(), Is.EqualTo("user@mail.com"));
        Assert.That(doc.RootElement.GetProperty("server").GetString(), Is.EqualTo("smtp.mail.com"));
    }

    [Test]
    public void ToResource_masks_token_in_telegram_settings()
    {
        var definition = new NotificationDefinition
        {
            Id = 2,
            Name = "My Telegram",
            Implementation = "Telegram",
            Settings = "{\"token\":\"123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11\",\"chat_id\":\"987654\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        Assert.That(doc.RootElement.GetProperty("token").GetString(), Is.EqualTo(NotificationController.PasswordMask));
        Assert.That(doc.RootElement.GetProperty("chat_id").GetString(), Is.EqualTo("987654"));
    }

    [Test]
    public void ToResource_masks_token_and_user_and_userKey_in_pushover_settings()
    {
        var definition = new NotificationDefinition
        {
            Id = 3,
            Name = "My Pushover",
            Implementation = "Pushover",
            Settings = "{\"token\":\"app_token_secret\",\"user\":\"user_key_secret\",\"userKey\":\"another_key\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        Assert.That(doc.RootElement.GetProperty("token").GetString(), Is.EqualTo(NotificationController.PasswordMask));
        Assert.That(doc.RootElement.GetProperty("user").GetString(), Is.EqualTo(NotificationController.PasswordMask));
        Assert.That(doc.RootElement.GetProperty("userKey").GetString(), Is.EqualTo(NotificationController.PasswordMask));
    }

    [Test]
    public void ToResource_masks_discord_webhook_secret_token_in_url()
    {
        var definition = new NotificationDefinition
        {
            Id = 4,
            Name = "My Discord",
            Implementation = "Discord",
            Settings = "{\"url\":\"https://discord.com/api/webhooks/1234567890/AbCdEfGhIjKlMnOpQrStUvWxYz\",\"username\":\"Seedarr\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        var maskedUrl = doc.RootElement.GetProperty("url").GetString();
        Assert.That(maskedUrl, Is.EqualTo("https://discord.com/api/webhooks/1234567890/********"));
        Assert.That(doc.RootElement.GetProperty("username").GetString(), Is.EqualTo("Seedarr"));
    }

    [Test]
    public void ToResource_masks_discord_webhookUrl_property_in_json_settings()
    {
        var definition = new NotificationDefinition
        {
            Id = 41,
            Name = "Discord webhookUrl",
            Implementation = "Discord",
            Settings = "{\"webhookUrl\":\"https://discord.com/api/webhooks/1234567890/AbCdEfGhIjKlMnOpQrStUvWxYz\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        var maskedUrl = doc.RootElement.GetProperty("webhookUrl").GetString();
        Assert.That(maskedUrl, Is.EqualTo("https://discord.com/api/webhooks/1234567890/********"));
        Assert.That(maskedUrl, Does.Not.Contain("AbCdEfGhIjKlMnOpQrStUvWxYz"));
    }

    [Test]
    public void MaskSettings_masks_slack_webhook_in_serverUrl_json_property()
    {
        var settings = "{\"serverUrl\":\"https://hooks.slack.com/services/T00000000/B00000000/SECRETTOKEN12345\"}";
        var masked = NotificationController.MaskSettings(settings, "Slack");

        using var doc = JsonDocument.Parse(masked);
        Assert.That(
            doc.RootElement.GetProperty("serverUrl").GetString(),
            Is.EqualTo("https://hooks.slack.com/services/T00000000/B00000000/********"));
    }

    [Test]
    public void Update_preserves_discord_webhookUrl_when_masked_in_json_settings()
    {
        var existing = new NotificationDefinition
        {
            Id = 42,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"webhookUrl\":\"https://discord.com/api/webhooks/99999/REAL_WEBHOOK_SECRET\"}"
        };
        _repository.Get(42).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 42,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"webhookUrl\":\"https://discord.com/api/webhooks/99999/********\"}"
        };

        var result = _controller.Update(42, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("REAL_WEBHOOK_SECRET")));
    }

    [Test]
    public void ToResource_masks_slack_webhook_secret_token_in_url()
    {
        var definition = new NotificationDefinition
        {
            Id = 5,
            Name = "My Slack",
            Implementation = "Slack",
            Settings = "{\"url\":\"https://hooks.slack.com/services/T00000000/B00000000/SECRETTOKEN12345\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        var maskedUrl = doc.RootElement.GetProperty("url").GetString();
        Assert.That(maskedUrl, Is.EqualTo("https://hooks.slack.com/services/T00000000/B00000000/********"));
    }

    [Test]
    public void ToResource_masks_gotify_query_token_in_url()
    {
        var definition = new NotificationDefinition
        {
            Id = 6,
            Name = "My Gotify",
            Implementation = "Gotify",
            Settings = "{\"url\":\"https://gotify.example.com/message?token=my_secret_token\",\"token\":\"my_secret_token\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        Assert.That(doc.RootElement.GetProperty("url").GetString(), Is.EqualTo("https://gotify.example.com/message?token=********"));
        Assert.That(doc.RootElement.GetProperty("token").GetString(), Is.EqualTo(NotificationController.PasswordMask));
    }

    [Test]
    public void RestoreUrl_restores_password_style_query_params_masked_by_MaskUrl()
    {
        var existing = "https://example.com/hook?userKey=REALUSERKEY&password=secretpass";
        var masked = NotificationController.MaskUrl(existing);

        Assert.That(masked, Does.Contain("userKey=********"));
        Assert.That(masked, Does.Contain("password=********"));

        var restored = NotificationController.RestoreUrl(masked, existing);
        Assert.That(restored, Is.EqualTo(existing));
    }

    [TestCase("#oldfragment", "#newfragment")]
    [TestCase("&mode=old", "&mode=new")]
    [TestCase("#old&fragment", "#new&fragment")]
    [TestCase("", "")]
    public void RestoreUrl_stops_query_value_at_ampersand_or_fragment(string oldSuffix, string newSuffix)
    {
        var existing = "https://example.com/hook?password=secretpass" + oldSuffix;
        var masked = "https://example.com/hook?password=********" + newSuffix;

        var restored = NotificationController.RestoreUrl(masked, existing);

        Assert.That(restored, Is.EqualTo("https://example.com/hook?password=secretpass" + newSuffix));
    }

    [Test]
    public void RestoreUrl_restores_userKey_and_token_query_params_together()
    {
        var existing = "https://example.com/hook?userKey=REALUSERKEY&token=REALTOKEN";
        var masked = NotificationController.MaskUrl(existing);

        var restored = NotificationController.RestoreUrl(masked, existing);
        Assert.That(restored, Is.EqualTo(existing));
    }

    [Test]
    public void Update_preserves_webhook_url_userKey_query_param_when_masked()
    {
        var existing = new NotificationDefinition
        {
            Id = 11,
            Name = "Webhook",
            Implementation = "Webhook",
            OnGrab = true,
            Settings = "{\"url\":\"https://example.com/hook?userKey=REALUSERKEY&token=REALTOKEN\"}"
        };
        _repository.Get(11).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 11,
            Name = "Webhook",
            Implementation = "Webhook",
            OnGrab = true,
            Settings = "{\"url\":\"https://example.com/hook?userKey=********&token=********\"}"
        };

        var result = _controller.Update(11, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("REALUSERKEY") && d.Settings.Contains("REALTOKEN")));
    }

    [Test]
    public void ToResource_masks_basic_auth_in_url()
    {
        var definition = new NotificationDefinition
        {
            Id = 7,
            Name = "My Webhook",
            Implementation = "Webhook",
            Settings = "{\"url\":\"https://admin:mysecretpassword@webhook.example.com/api\"}"
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        using var doc = JsonDocument.Parse(resource.Settings);
        Assert.That(doc.RootElement.GetProperty("url").GetString(), Is.EqualTo("https://admin:********@webhook.example.com/api"));
    }

    [Test]
    public void ToResource_returns_null_when_definition_is_null()
    {
        Assert.That(NotificationController.ToResource(null), Is.Null);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void ToResource_handles_null_or_empty_settings(string emptySettings)
    {
        var definition = new NotificationDefinition
        {
            Id = 8,
            Name = "Empty",
            Implementation = "Webhook",
            Settings = emptySettings
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource, Is.Not.Null);
        Assert.That(resource.Settings, Is.EqualTo(emptySettings));
    }

    [Test]
    public void GetAll_maps_categories_and_tags()
    {
        var list = new List<NotificationDefinition>
        {
            new()
            {
                Id = 1,
                Name = "N1",
                Categories = new List<string> { "Cat1" },
                Tags = new List<int> { 10 }
            },
            new()
            {
                Id = 2,
                Name = "N2",
                Categories = null,
                Tags = null
            }
        };

        _repository.All().Returns(list);

        var result = _controller.GetAll();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var items = (List<NotificationResource>)okResult.Value;

        Assert.That(items.Count, Is.EqualTo(2));
        Assert.That(items[0].Categories, Is.EquivalentTo(new[] { "Cat1" }));
        Assert.That(items[0].Tags, Is.EquivalentTo(new[] { 10 }));
        Assert.That(items[1].Categories, Is.Not.Null);
        Assert.That(items[1].Categories, Is.Empty);
        Assert.That(items[1].Tags, Is.Not.Null);
        Assert.That(items[1].Tags, Is.Empty);
    }

    [Test]
    public void GetAll_returns_masked_resources()
    {
        var list = new List<NotificationDefinition>
        {
            new() { Id = 1, Name = "Tele", Implementation = "Telegram", Settings = "{\"token\":\"token123\"}" },
            new() { Id = 2, Name = "Mail", Implementation = "Email", Settings = "{\"password\":\"pass123\"}" }
        };
        _repository.All().Returns(list);

        var result = _controller.GetAll();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var resources = (List<NotificationResource>)okResult.Value;
        Assert.That(resources, Has.Count.EqualTo(2));
        Assert.That(resources[0].Settings, Does.Contain(NotificationController.PasswordMask));
        Assert.That(resources[1].Settings, Does.Contain(NotificationController.PasswordMask));
    }

    [Test]
    public void GetById_returns_masked_resource()
    {
        var definition = new NotificationDefinition
        {
            Id = 10,
            Name = "Tele",
            Implementation = "Telegram",
            Settings = "{\"token\":\"secrettoken\"}"
        };
        _repository.Get(10).Returns(definition);

        var result = _controller.GetById(10);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var resource = (NotificationResource)okResult.Value;
        Assert.That(resource.Settings, Does.Contain(NotificationController.PasswordMask));
    }

    [Test]
    public void GetById_returns_not_found_when_missing()
    {
        _repository.Get(99).Returns((NotificationDefinition)null);

        var result = _controller.GetById(99);

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public void Create_with_masked_discord_webhook_and_id_zero_returns_bad_request()
    {
        var resource = new NotificationResource
        {
            Id = 0,
            Name = "Discord Clone",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"url\":\"https://discord.com/api/webhooks/12345/********\",\"username\":\"Seedarr\"}"
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _repository.DidNotReceive().Insert(Arg.Any<NotificationDefinition>());
    }

    [Test]
    public void Create_with_masked_password_and_id_zero_returns_bad_request()
    {
        var resource = new NotificationResource
        {
            Name = "Email Clone",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"password\":\"********\"}"
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _repository.DidNotReceive().Insert(Arg.Any<NotificationDefinition>());
    }

    [Test]
    public void Create_with_masked_settings_and_unknown_source_id_returns_bad_request()
    {
        _repository.Get(99).Returns((NotificationDefinition)null);

        var resource = new NotificationResource
        {
            Id = 99,
            Name = "Discord Copy",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"url\":\"https://discord.com/api/webhooks/12345/********\"}"
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        _repository.DidNotReceive().Insert(Arg.Any<NotificationDefinition>());
    }

    [Test]
    public void Create_with_masked_settings_and_valid_source_id_restores_secrets_and_inserts()
    {
        var incomingSettings = "{\"url\":\"https://discord.com/api/webhooks/12345/********\",\"username\":\"Seedarr\"}";
        var existingSettings = "{\"url\":\"https://discord.com/api/webhooks/12345/REAL_DISCORD_TOKEN\",\"username\":\"Seedarr\"}";
        Assert.That(
            NotificationController.RestoreSecrets(incomingSettings, existingSettings, "Discord"),
            Does.Contain("REAL_DISCORD_TOKEN"));

        var source = new NotificationDefinition
        {
            Id = 3,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = existingSettings
        };
        _repository.Get(3).Returns(source);
        _repository.Insert(Arg.Any<NotificationDefinition>()).Returns(callInfo =>
        {
            var def = callInfo.Arg<NotificationDefinition>();
            def.Id = 50;
            return def;
        });

        var resource = new NotificationResource
        {
            Id = 3,
            Name = "Discord Copy",
            Implementation = "Discord",
            OnGrab = true,
            Settings = incomingSettings
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Insert(Arg.Is<NotificationDefinition>(d =>
            d.Name == "Discord Copy" && d.Settings != null && d.Settings.Contains("REAL_DISCORD_TOKEN")));
    }

    [Test]
    public void SettingsContainMaskedSecrets_detects_password_mask_in_json()
    {
        var settings = "{\"token\":\"********\",\"chat_id\":\"123\"}";
        Assert.That(NotificationController.SettingsContainMaskedSecrets(settings, "Telegram"), Is.True);
        Assert.That(NotificationController.SettingsContainMaskedSecrets("{\"chat_id\":\"123\"}", "Telegram"), Is.False);
    }

    [Test]
    public void Create_saves_definition_and_returns_masked_resource()
    {
        var inputResource = new NotificationResource
        {
            Name = "New Email",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"username\":\"user@mail.com\",\"password\":\"plaintext_password\"}"
        };

        _repository.Insert(Arg.Any<NotificationDefinition>()).Returns(callInfo =>
        {
            var def = callInfo.Arg<NotificationDefinition>();
            def.Id = 15;
            return def;
        });

        var result = _controller.Create(inputResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var returned = (NotificationResource)okResult.Value;

        // Saved definition in DB had plaintext password
        _repository.Received(1).Insert(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("plaintext_password")));

        // Returned resource to client has masked password
        Assert.That(returned.Settings, Does.Contain(NotificationController.PasswordMask));
        Assert.That(returned.Settings, Does.Not.Contain("plaintext_password"));
    }

    [Test]
    public void Update_with_null_resource_returns_bad_request()
    {
        var result = _controller.Update(1, null);

        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public void Update_with_partial_json_preserves_existing_trigger_flags()
    {
        var existing = new NotificationDefinition
        {
            Id = 5,
            Name = "Webhook",
            Implementation = "Webhook",
            OnGrab = false,
            OnMediaInspected = true,
            OnDownloadComplete = false,
            OnSeedGoalReached = false,
            OnHealthIssue = false,
            OnHealthRestored = false,
            OnManualInteractionRequired = false,
            OnBackupFailed = false,
            Settings = "{\"url\":\"https://example.com/hook\"}",
        };
        _repository.Get(5).Returns(existing);

        using var doc = JsonDocument.Parse("{\"name\":\"Renamed\"}");
        var result = _controller.Update(5, doc.RootElement);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Name == "Renamed" &&
            d.OnGrab == false &&
            d.OnMediaInspected == true));
    }

    [Test]
    public void Update_with_no_active_triggers_returns_bad_request()
    {
        var resource = new NotificationResource
        {
            Id = 1,
            Name = "Discord Channel",
            Implementation = "Discord",
            OnGrab = false,
            OnDownloadComplete = false,
            OnMediaInspected = false,
            OnExtractComplete = false,
            OnSeedGoalReached = false,
            OnTorrentDeleted = false,
            OnHealthIssue = false,
            OnHealthRestored = false,
            OnManualInteractionRequired = false,
            OnApplicationUpdate = false,
            OnBackupComplete = false,
            OnBackupFailed = false,
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("At least one notification trigger must be enabled"));
    }

    [Test]
    public void Update_preserves_existing_password_when_masked_asterisks_submitted()
    {
        var existing = new NotificationDefinition
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"StoredSecretPassword\"}"
        };
        _repository.Get(1).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 1,
            Name = "Mail Renamed",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"********\"}"
        };

        var result = _controller.Update(1, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("StoredSecretPassword") && !d.Settings.Contains("********")));
    }

    [Test]
    public void Update_preserves_existing_password_when_empty_string_submitted()
    {
        var existing = new NotificationDefinition
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"StoredSecretPassword\"}"
        };
        _repository.Get(1).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 1,
            Name = "Mail Renamed",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"\"}"
        };

        var result = _controller.Update(1, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("StoredSecretPassword")));
    }

    [Test]
    public void Update_updates_password_when_new_unmasked_value_submitted()
    {
        var existing = new NotificationDefinition
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"OldPassword\"}"
        };
        _repository.Get(1).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"BrandNewPassword\"}"
        };

        var result = _controller.Update(1, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("BrandNewPassword") && !d.Settings.Contains("OldPassword")));
    }

    [Test]
    public void Update_stores_password_containing_asterisk_when_explicitly_submitted()
    {
        var existing = new NotificationDefinition
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"plain\"}"
        };
        _repository.Get(1).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 1,
            Name = "Mail",
            Implementation = "Email",
            OnGrab = true,
            Settings = "{\"server\":\"smtp.mail.com\",\"username\":\"user\",\"password\":\"p*ssw0rd\"}"
        };

        var result = _controller.Update(1, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("p*ssw0rd") && !d.Settings.Contains("\"password\":\"plain\"")));
    }

    [Test]
    public void SettingsContainMaskedSecrets_ignores_literal_asterisk_in_sensitive_password()
    {
        var settings = "{\"password\":\"p*ssw0rd\",\"server\":\"smtp.mail.com\"}";
        Assert.That(NotificationController.SettingsContainMaskedSecrets(settings, "Email"), Is.False);
    }

    [Test]
    public void Update_preserves_existing_telegram_token_when_masked()
    {
        var existing = new NotificationDefinition
        {
            Id = 2,
            Name = "Tele",
            Implementation = "Telegram",
            OnGrab = true,
            Settings = "{\"token\":\"123456:ABC-DEF1234ghIkl\",\"chat_id\":\"123\"}"
        };
        _repository.Get(2).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 2,
            Name = "Tele",
            Implementation = "Telegram",
            OnGrab = true,
            Settings = "{\"token\":\"********\",\"chat_id\":\"456\"}"
        };

        var result = _controller.Update(2, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("123456:ABC-DEF1234ghIkl") && d.Settings.Contains("456")));
    }

    [Test]
    public void Update_preserves_existing_discord_webhook_url_when_masked()
    {
        var existing = new NotificationDefinition
        {
            Id = 3,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"url\":\"https://discord.com/api/webhooks/12345/REAL_DISCORD_TOKEN\",\"username\":\"Seedarr\"}"
        };
        _repository.Get(3).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 3,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"url\":\"https://discord.com/api/webhooks/12345/********\",\"username\":\"UpdatedSeedarr\"}"
        };

        var result = _controller.Update(3, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("REAL_DISCORD_TOKEN") && d.Settings.Contains("UpdatedSeedarr")));
    }

    [Test]
    public void Update_preserves_existing_pushover_credentials_when_masked()
    {
        var existing = new NotificationDefinition
        {
            Id = 4,
            Name = "Pushover",
            Implementation = "Pushover",
            OnGrab = true,
            Settings = "{\"token\":\"stored_token\",\"user\":\"stored_user\"}"
        };
        _repository.Get(4).Returns(existing);

        var updateResource = new NotificationResource
        {
            Id = 4,
            Name = "Pushover",
            Implementation = "Pushover",
            OnGrab = true,
            Settings = "{\"token\":\"********\",\"user\":\"********\"}"
        };

        var result = _controller.Update(4, updateResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Settings.Contains("stored_token") && d.Settings.Contains("stored_user")));
    }

    [Test]
    public void Update_returns_not_found_when_missing()
    {
        _repository.Get(99).Returns((NotificationDefinition)null);

        var result = _controller.Update(99, new NotificationResource { Id = 99, OnGrab = true });

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public async Task TestDirect_with_existing_id_restores_stored_credentials_before_test()
    {
        var existing = new NotificationDefinition
        {
            Id = 5,
            Name = "Webhook",
            Implementation = "Webhook",
            Settings = "{\"url\":\"https://93.184.216.34/api?token=REAL_SECRET_TOKEN\"}"
        };
        _repository.Get(5).Returns(existing);

        _dispatcher.DispatchDetailedAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string>())
            .Returns(new WebhookDispatchResult { Success = true, Message = "OK" });

        var testResource = new NotificationResource
        {
            Id = 5,
            Implementation = "Webhook",
            OnSeedGoalReached = true,
            Categories = new List<string> { "Anime", "Documentary" },
            Tags = new List<int> { 5 },
            Settings = "{\"url\":\"https://93.184.216.34/api?token=********\"}"
        };

        var result = await _controller.TestDirect(testResource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        await _dispatcher.Received(1).DispatchDetailedAsync(
            Arg.Is<string>(url => url.Contains("REAL_SECRET_TOKEN")),
            Arg.Any<object>(),
            Arg.Any<string>());
    }

    [Test]
    public void GetSchema_returns_available_schemas_from_factory()
    {
        var definitions = new List<NotificationDefinition>
        {
            new() { Name = "Discord", Implementation = "Discord", ConfigContract = "DiscordSettings" },
            new() { Name = "Telegram", Implementation = "Telegram", ConfigContract = "TelegramSettings" },
            new() { Name = "Email", Implementation = "Email", ConfigContract = "EmailSettings" }
        };
        _factory.GetDefaultDefinitions().Returns(definitions);

        var result = _controller.GetSchema();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var schemas = (List<NotificationResource>)okResult.Value;

        Assert.That(schemas, Has.Count.EqualTo(3));
        Assert.That(schemas.Select(s => s.Implementation), Does.Contain("Discord"));
        Assert.That(schemas.Select(s => s.Implementation), Does.Contain("Telegram"));
        Assert.That(schemas.Select(s => s.Implementation), Does.Contain("Email"));
    }

    [Test]
    public void GetSchema_returns_empty_when_factory_is_null()
    {
        var controller = new NotificationController(_repository, _dispatcher, _scriptService, null);

        var result = controller.GetSchema();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var okResult = (OkObjectResult)result.Result;
        var schemas = (List<NotificationResource>)okResult.Value;

        Assert.That(schemas, Is.Empty);
    }

    [Test]
    public async Task TestDirect_should_return_bad_request_when_resource_is_null()
    {
        var result = await _controller.TestDirect(null);
        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public async Task TestDirect_CustomScript_should_fail_when_path_is_empty()
    {
        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = "{\"path\":\"\"}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("Script path is required"));
    }

    [Test]
    public async Task TestDirect_CustomScript_should_fail_when_path_contains_null_byte()
    {
        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = "{\"path\":\"/usr/bin/script\0.sh\"}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("invalid characters"));
    }

    [Test]
    public async Task TestDirect_CustomScript_should_fail_when_path_is_relative()
    {
        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = "{\"path\":\"relative/path/script.sh\"}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("absolute path"));
    }

    [TestCase("/tmp/exploit.sh")]
    [TestCase("/var/tmp/script.sh")]
    [TestCase("/home/user/my_script.sh")]
    [TestCase("/root/run.sh")]
    public async Task TestDirect_CustomScript_should_fail_when_path_is_outside_authorized_directories(string unauthorizedPath)
    {
        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = $"{{\"path\":\"{unauthorizedPath}\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("not permitted"));
    }

    [Test]
    public void Create_CustomScript_should_reject_path_outside_authorized_directories()
    {
        var resource = new NotificationResource
        {
            Name = "Evil Script",
            Implementation = "CustomScript",
            OnGrab = true,
            Settings = "{\"path\":\"/tmp/evil.sh\"}",
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value as string, Does.Contain("not permitted"));
        _repository.DidNotReceive().Insert(Arg.Any<NotificationDefinition>());
    }

    [Test]
    public void Create_CustomScript_should_accept_path_under_configured_CustomScriptsDirectory()
    {
        var customDir = Path.Combine(Path.GetTempPath(), "seedarr-notify-scripts-1072");
        var config = Substitute.For<IConfigService>();
        config.CustomScriptsDirectory.Returns(customDir);
        var controller = new NotificationController(
            _repository,
            _dispatcher,
            _scriptService,
            _factory,
            config);

        var scriptPath = Path.Combine(customDir, "notify.sh");
        var resource = new NotificationResource
        {
            Name = "Custom Dir Script",
            Implementation = "CustomScript",
            OnGrab = true,
            Settings = $"{{\"path\":\"{scriptPath.Replace("\\", "\\\\")}\"}}",
        };

        _repository.Insert(Arg.Any<NotificationDefinition>()).Returns(callInfo =>
        {
            var def = callInfo.Arg<NotificationDefinition>();
            def.Id = 99;
            return def;
        });

        var result = controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Insert(Arg.Any<NotificationDefinition>());
    }

    [Test]
    public async Task TestDirect_CustomScript_under_scripts_root_should_fail_with_missing_file_not_allowlist()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix /scripts root is not in the Windows allowlist.");
        }

        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = "{\"path\":\"/scripts/nonexistent_seedarr_test_1072.sh\"}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("does not exist"));
        Assert.That(testResult.Message, Does.Not.Contain("not permitted"));
    }

    [Test]
    public async Task Test_by_id_CustomScript_should_fail_when_path_is_outside_authorized_directories()
    {
        _repository.Get(7).Returns(new NotificationDefinition
        {
            Id = 7,
            Name = "Evil Script",
            Implementation = "CustomScript",
            Settings = "{\"path\":\"/tmp/evil.sh\"}",
        });

        var actionResult = await _controller.Test(7);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("not permitted"));
        await _scriptService.DidNotReceive().ExecuteScriptAsync(Arg.Any<string>(), Arg.Any<Torrent>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public async Task TestDirect_CustomScript_should_fail_when_file_does_not_exist_in_authorized_directory()
    {
        var nonexistentPath = OperatingSystem.IsWindows()
            ? @"C:\Program Files\Seedarr\Scripts\nonexistent_test_script_9999.bat"
            : "/usr/local/bin/nonexistent_test_script_9999.sh";

        var resource = new NotificationResource
        {
            Implementation = "CustomScript",
            Settings = $"{{\"path\":\"{nonexistentPath}\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("does not exist"));
    }

    [TestCase("http://127.0.0.1:8080/webhook")]
    [TestCase("http://localhost:5000/api")]
    [TestCase("http://169.254.169.254/latest/meta-data")]
    [TestCase("http://metadata.google.internal/computeMetadata/v1/")]
    public async Task Test_Webhook_should_reject_ssrf_urls(string prohibitedUrl)
    {
        var resource = new NotificationResource
        {
            Implementation = "Webhook",
            Settings = $"{{\"url\":\"{prohibitedUrl}\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("SSRF protection"));
    }

    [Test]
    public async Task Test_Webhook_should_fail_when_url_is_missing()
    {
        var resource = new NotificationResource
        {
            Implementation = "Webhook",
            Settings = "{\"url\":\"\"}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("URL is required"));
    }

    [Test]
    public async Task Test_Webhook_should_return_detailed_diagnostic_on_http_failure()
    {
        var publicUrl = "https://93.184.216.34/webhook";
        _dispatcher.DispatchDetailedAsync(Arg.Is(publicUrl), Arg.Any<object>(), Arg.Any<string>())
            .Returns(new WebhookDispatchResult
            {
                Success = false,
                StatusCode = HttpStatusCode.InternalServerError,
                Message = "Webhook endpoint returned HTTP 500 (Internal Server Error).",
            });

        var resource = new NotificationResource
        {
            Implementation = "Webhook",
            Settings = $"{{\"url\":\"{publicUrl}\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("HTTP 500"));
    }

    [Test]
    public async Task Test_Webhook_should_forward_status_code_and_response_body_snippet_in_test_result()
    {
        var publicUrl = "https://93.184.216.34/webhook";
        var snippet = "{\"message\": \"Invalid Form Body\", \"code\": 50035}";
        _dispatcher.DispatchDetailedAsync(Arg.Is(publicUrl), Arg.Any<object>(), Arg.Any<string>())
            .Returns(new WebhookDispatchResult
            {
                Success = false,
                StatusCode = HttpStatusCode.BadRequest,
                ResponseBodySnippet = snippet,
                Message = $"Webhook endpoint returned HTTP 400 (Bad Request): {snippet}",
            });

        var resource = new NotificationResource
        {
            Implementation = "Webhook",
            Settings = $"{{\"url\":\"{publicUrl}\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.StatusCode, Is.EqualTo(400));
        Assert.That(testResult.ResponseBodySnippet, Is.EqualTo(snippet));
        Assert.That(testResult.Message, Does.Contain("HTTP 400 (Bad Request)"));
        Assert.That(testResult.Message, Does.Contain(snippet));
    }

    [TestCase("127.0.0.1")]
    [TestCase("localhost")]
    [TestCase("169.254.169.254")]
    public async Task Test_Email_should_fail_when_host_is_unsafe(string unsafeHost)
    {
        var resource = new NotificationResource
        {
            Implementation = "Email",
            Settings = $"{{\"host\":\"{unsafeHost}\",\"port\":587,\"to\":\"user@example.com\",\"from\":\"test@example.com\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("not permitted"));
    }

    [TestCase(22)]
    [TestCase(80)]
    [TestCase(8080)]
    public async Task Test_Email_should_fail_when_port_is_prohibited(int prohibitedPort)
    {
        var resource = new NotificationResource
        {
            Implementation = "Email",
            Settings = $"{{\"host\":\"93.184.216.34\",\"port\":{prohibitedPort},\"to\":\"user@example.com\",\"from\":\"test@example.com\"}}",
        };

        var actionResult = await _controller.TestDirect(resource);
        var okResult = actionResult.Result as OkObjectResult;
        Assert.That(okResult, Is.Not.Null);

        var testResult = okResult.Value as NotificationTestResult;
        Assert.That(testResult, Is.Not.Null);
        Assert.That(testResult.Success, Is.False);
        Assert.That(testResult.Message, Does.Contain("port"));
        Assert.That(testResult.Message, Does.Contain("is not permitted"));
    }

    [Test]
    public void ToResource_maps_fallback_notification_id()
    {
        var definition = new NotificationDefinition
        {
            Id = 1,
            Name = "Primary",
            Implementation = "Discord",
            FallbackNotificationId = 2,
        };

        var resource = NotificationController.ToResource(definition);

        Assert.That(resource.FallbackNotificationId, Is.EqualTo(2));
    }

    [Test]
    public void Create_persists_fallback_notification_id_when_target_exists()
    {
        var fallback = new NotificationDefinition { Id = 2, Name = "Email backup", Implementation = "Email" };
        _repository.Get(2).Returns(fallback);

        var resource = new NotificationResource
        {
            Name = "Discord primary",
            Implementation = "Discord",
            OnGrab = true,
            FallbackNotificationId = 2,
        };

        _repository.Insert(Arg.Any<NotificationDefinition>()).Returns(callInfo =>
        {
            var def = callInfo.Arg<NotificationDefinition>();
            def.Id = 1;
            return def;
        });

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Insert(Arg.Is<NotificationDefinition>(d => d.FallbackNotificationId == 2));
    }

    [Test]
    public void Create_with_unknown_fallback_returns_bad_request()
    {
        _repository.Get(99).Returns((NotificationDefinition)null);

        var resource = new NotificationResource
        {
            Name = "Discord primary",
            Implementation = "Discord",
            OnGrab = true,
            FallbackNotificationId = 99,
        };

        var result = _controller.Create(resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("Fallback notification with ID 99 was not found."));
    }

    [Test]
    public void Update_with_self_fallback_returns_bad_request()
    {
        var existing = new NotificationDefinition
        {
            Id = 5,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
        };
        _repository.Get(5).Returns(existing);

        var resource = new NotificationResource
        {
            Id = 5,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            FallbackNotificationId = 5,
        };

        var result = _controller.Update(5, resource);

        Assert.That(result.Result, Is.InstanceOf<BadRequestObjectResult>());
        var badRequest = (BadRequestObjectResult)result.Result;
        Assert.That(badRequest.Value, Is.EqualTo("A notification cannot use itself as a fallback notification."));
    }

    [Test]
    public void Update_persists_fallback_notification_id_when_target_exists()
    {
        var existing = new NotificationDefinition
        {
            Id = 1,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
        };
        var fallback = new NotificationDefinition { Id = 2, Name = "Email", Implementation = "Email" };
        _repository.Get(1).Returns(existing);
        _repository.Get(2).Returns(fallback);

        var resource = new NotificationResource
        {
            Id = 1,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            FallbackNotificationId = 2,
        };

        var result = _controller.Update(1, resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d => d.FallbackNotificationId == 2));
    }

    [Test]
    public void Delete_clears_fallback_references_before_removing_notification()
    {
        var primary = new NotificationDefinition
        {
            Id = 1,
            Name = "Discord primary",
            Implementation = "Discord",
            OnGrab = true,
            FallbackNotificationId = 2,
        };
        var backup = new NotificationDefinition { Id = 2, Name = "Email backup", Implementation = "Email" };
        _repository.All().Returns(new List<NotificationDefinition> { primary, backup });

        var result = _controller.Delete(2);

        Assert.That(result, Is.InstanceOf<OkResult>());
        _repository.Received(1).UpdateMany(Arg.Is<IEnumerable<NotificationDefinition>>(items =>
            items.Count() == 1 && items.Single().Id == 1 && items.Single().FallbackNotificationId == null));
        _repository.Received(1).Delete(2);
    }

    [Test]
    public void Delete_without_fallback_references_deletes_only()
    {
        var notif = new NotificationDefinition { Id = 2, Name = "Email", Implementation = "Email" };
        _repository.All().Returns(new List<NotificationDefinition> { notif });

        var result = _controller.Delete(2);

        Assert.That(result, Is.InstanceOf<OkResult>());
        _repository.DidNotReceive().UpdateMany(Arg.Any<IEnumerable<NotificationDefinition>>());
        _repository.Received(1).Delete(2);
    }

    [Test]
    public void GetSchema_returns_factory_defaults_as_resources()
    {
        var definition = new NotificationDefinition
        {
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
        };
        _factory.GetDefaultDefinitions().Returns(new List<NotificationDefinition> { definition });

        var result = _controller.GetSchema();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var resources = ((OkObjectResult)result.Result!).Value as List<NotificationResource>;
        Assert.That(resources, Has.Count.EqualTo(1));
        Assert.That(resources![0].Implementation, Is.EqualTo("Discord"));
    }

    [Test]
    public void GetSchema_without_factory_returns_empty_list()
    {
        var controller = new NotificationController(_repository, _dispatcher, _scriptService, notificationFactory: null);

        var result = controller.GetSchema();

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var resources = ((OkObjectResult)result.Result!).Value as List<NotificationResource>;
        Assert.That(resources, Is.Empty);
    }

    [Test]
    public void Update_with_json_element_rejects_non_object_body()
    {
        using var doc = JsonDocument.Parse("\"not-an-object\"");
        var result = _controller.Update(1, doc.RootElement);
        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public void Update_with_json_element_merges_partial_properties()
    {
        var existing = new NotificationDefinition
        {
            Id = 7,
            Name = "Webhook",
            Implementation = "Webhook",
            OnGrab = true,
            Settings = "{\"url\":\"https://example.com/hook\"}",
        };
        _repository.Get(7).Returns(existing);

        using var doc = JsonDocument.Parse("{\"name\":\"Webhook Renamed\"}");
        var result = _controller.Update(7, doc.RootElement);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d =>
            d.Id == 7 && d.Name == "Webhook Renamed" && d.OnGrab));
    }

    [Test]
    public void UpdateWithoutId_returns_bad_request_when_id_missing()
    {
        var result = _controller.UpdateWithoutId(new NotificationResource { Name = "x", OnGrab = true });
        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public void UpdateWithoutId_delegates_to_update_by_body_id()
    {
        var existing = new NotificationDefinition
        {
            Id = 9,
            Name = "Slack",
            Implementation = "Slack",
            OnGrab = true,
            Settings = "{\"url\":\"https://example.com/slack\"}",
        };
        _repository.Get(9).Returns(existing);

        var resource = new NotificationResource
        {
            Id = 9,
            Name = "Slack Renamed",
            Implementation = "Slack",
            OnGrab = true,
            Settings = "{\"url\":\"https://example.com/slack\"}",
        };

        var result = _controller.UpdateWithoutId(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        _repository.Received(1).Update(Arg.Is<NotificationDefinition>(d => d.Name == "Slack Renamed"));
    }

    [Test]
    public async Task Test_returns_not_found_when_notification_missing()
    {
        _repository.Get(404).Returns((NotificationDefinition)null);

        var result = await _controller.Test(404);

        Assert.That(result.Result, Is.InstanceOf<NotFoundResult>());
    }

    [Test]
    public async Task Test_dispatches_discord_webhook_and_returns_result()
    {
        var existing = new NotificationDefinition
        {
            Id = 3,
            Name = "Discord",
            Implementation = "Discord",
            OnGrab = true,
            Settings = "{\"webhookUrl\":\"https://example.com/discord\"}",
        };
        _repository.Get(3).Returns(existing);
        _dispatcher.DispatchDetailedAsync(
                Arg.Is("https://example.com/discord"),
                Arg.Any<object>(),
                Arg.Any<string>())
            .Returns(Task.FromResult(new WebhookDispatchResult
            {
                Success = true,
                Message = "ok",
                StatusCode = HttpStatusCode.OK,
            }));

        var result = await _controller.Test(3);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var testResult = ((OkObjectResult)result.Result!).Value as NotificationTestResult;
        Assert.That(testResult!.Success, Is.True);
        await _dispatcher.Received(1).DispatchDetailedAsync(
            Arg.Is("https://example.com/discord"),
            Arg.Any<object>(),
            Arg.Any<string>());
    }

    [Test]
    public async Task TestDirect_returns_bad_request_for_null_resource()
    {
        var result = await _controller.TestDirect(null);
        Assert.That(result.Result, Is.InstanceOf<BadRequestResult>());
    }

    [Test]
    public async Task TestDirect_routes_telegram_payload_through_webhook_dispatcher()
    {
        var resource = new NotificationResource
        {
            Name = "Telegram",
            Implementation = "Telegram",
            OnGrab = true,
            Settings = "{\"botToken\":\"token\",\"chat_id\":\"12345\"}",
        };
        _dispatcher.DispatchDetailedAsync(
                Arg.Is("https://api.telegram.org/bottoken/sendMessage"),
                Arg.Any<object>(),
                Arg.Any<string>())
            .Returns(Task.FromResult(new WebhookDispatchResult { Success = true, Message = "sent" }));

        var result = await _controller.TestDirect(resource);

        Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
        var testResult = ((OkObjectResult)result.Result!).Value as NotificationTestResult;
        Assert.That(testResult!.Success, Is.True);
    }

    [Test]
    public void NotificationController_should_have_proper_authorization_policies()
    {
        var classAttr = typeof(NotificationController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.That(classAttr.Policy, Is.EqualTo(Policies.Reader));

        Assert.That(typeof(NotificationController).GetMethod(nameof(NotificationController.Create))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
        Assert.That(typeof(NotificationController).GetMethod(
            nameof(NotificationController.Update), new[] { typeof(int), typeof(JsonElement) })!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
        Assert.That(typeof(NotificationController).GetMethod(nameof(NotificationController.UpdateWithoutId))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
        Assert.That(typeof(NotificationController).GetMethod(nameof(NotificationController.Delete))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
        Assert.That(typeof(NotificationController).GetMethod(nameof(NotificationController.Test), new[] { typeof(int) })!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
        Assert.That(typeof(NotificationController).GetMethod(nameof(NotificationController.TestDirect))!
            .GetCustomAttribute<AuthorizeAttribute>()!.Policy, Is.EqualTo(Policies.AdminOnly));
    }
}
