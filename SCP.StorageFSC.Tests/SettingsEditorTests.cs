using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using scp.filestorage.webui.Models;
using scp.filestorage.webui.Services;

namespace SCP.StorageFSC.Tests;

public sealed class SettingsEditorTests
{
    [Theory]
    [InlineData(1L)]
    [InlineData(524288L)]
    [InlineData(1048577L)]
    [InlineData(long.MaxValue)]
    public void RepeatedDisplayUnitChanges_PreserveCanonicalBytes(long bytes)
    {
        var editor = new ExactByteEditor();
        editor.Load(bytes, 1, long.MaxValue);
        for (var index = 0; index < 20; index++)
            foreach (var unit in Enum.GetValues<ByteDisplayUnit>()) Assert.True(editor.SetUnit(unit));
        Assert.Equal(bytes, editor.Bytes);
    }

    [Fact]
    public void InvalidText_IsPreservedAndCannotChangeItsUnit()
    {
        var editor = new ExactByteEditor();
        editor.Load(1048577, 1, long.MaxValue);
        Assert.False(editor.SetText("0.1"));
        Assert.False(editor.SetUnit(ByteDisplayUnit.Bytes));
        Assert.Equal("0.1", editor.Text);
        Assert.Equal(ByteDisplayUnit.MiB, editor.Unit);
        Assert.Equal(1048577, editor.Bytes);
    }

    [Fact]
    public void RevisionConflict_PreservesCompleteDirtyDraftUntilExplicitReapply()
    {
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(Response(4));
        editor.Upload.SetText("0.5");
        editor.Values.CompletedTaskRetentionDays = 17;
        var current = Response(5) with { Settings = Values() with { CompletedTaskRetentionDays = 31 } };
        editor.PreserveConflict(current);
        Assert.Equal("0.5", editor.Upload.Text);
        Assert.Equal(17, editor.Values.CompletedTaskRetentionDays);
        Assert.Equal(4, editor.ExpectedRevision);
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.ReapplyDraft();
        Assert.True(editor.TryCreateRequest(out var request, out var error), error);
        Assert.Equal(5, request!.ExpectedRevision);
        Assert.Equal(17, request.Settings.CompletedTaskRetentionDays);
        Assert.Equal(524288, request.Settings.UploadBytesPerSecond);
        Assert.Equal(31, current.Settings.CompletedTaskRetentionDays);
    }

    [Fact]
    public void LoadingCurrentRevision_ReplacesDraftWithoutMutatingResponse()
    {
        var current = Response(5);
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(current);
        editor.Values.MaxConcurrentUploads = 99;
        editor.Load(current);
        Assert.Equal(4, editor.Values.MaxConcurrentUploads);
        Assert.Equal(4, current.Settings.MaxConcurrentUploads);
        Assert.Equal(5, editor.ExpectedRevision);
    }

    [Fact]
    public void SubmissionGuard_RejectsDuplicateUntilCompletion()
    {
        var editor = new FileTransferSettingsEditorModel();
        Assert.True(editor.TryBeginSave());
        Assert.False(editor.TryBeginSave());
        editor.EndSave();
        Assert.True(editor.TryBeginSave());
        editor.EndSave();
    }

    [Fact]
    public void Snapshot_IsIndependentOfFurtherFormChangesAndIncludesExactByteValues()
    {
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(Response(7));
        editor.Upload.SetText("1.00000095367431640625");
        Assert.True(editor.TryCreateRequest(out var request, out var error), error);
        editor.Values.MaxConcurrentUploads = 8;
        Assert.Equal(4, request!.Settings.MaxConcurrentUploads);
        Assert.Equal(1048577, request.Settings.UploadBytesPerSecond);
        Assert.Equal(7, request.ExpectedRevision);
    }

    [Fact]
    public void ServerCapabilities_ControlValidationIncludingConditionalCleanupInterval()
    {
        var response = Response(1) with
        {
            Settings = Values() with { MaxConcurrentDownloads = 4 },
            Constraints = Constraints() with { MaxConcurrency = 4, MaxRetentionDays = 30 }
        };
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(response);
        editor.Values.MaxConcurrentUploads = 5;
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.Values.MaxConcurrentUploads = 4;
        editor.Values.CompletedTaskRetentionDays = 31;
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.Values.CompletedTaskRetentionDays = 30;
        editor.Values.CleanupInterval = "00:00:00";
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.Values.CleanupEnabled = false;
        Assert.True(editor.TryCreateRequest(out _, out var error), error);
        editor.Values.CleanupInitialDelay = "999.00:00:00";
        Assert.False(editor.TryCreateRequest(out _, out _));
    }

    [Fact]
    public void CleanupInterval_UsesServerMinimumAndAllowsDisabledZero()
    {
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(Response(1));
        editor.Values.CleanupInterval = "00:00:00.0000001";
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.Values.CleanupInterval = "00:00:00.001";
        Assert.True(editor.TryCreateRequest(out _, out var error), error);
        editor.Values.CleanupEnabled = false;
        editor.Values.CleanupInterval = "00:00:00";
        Assert.True(editor.TryCreateRequest(out _, out error), error);
    }

    [Fact]
    public void CleanupInterval_AdaptsToChangedServerMinimum()
    {
        var editor = new FileTransferSettingsEditorModel();
        editor.Load(Response(1) with { Constraints = Constraints() with { MinCleanupIntervalMilliseconds = 250 } });
        editor.Values.CleanupInterval = "00:00:00.249";
        Assert.False(editor.TryCreateRequest(out _, out _));
        editor.Values.CleanupInterval = "00:00:00.250";
        Assert.True(editor.TryCreateRequest(out _, out var error), error);
    }

    [Fact]
    public async Task ApiClient_SendsOneFullRevisionedSnapshotAndDoesNotUsePerKeyWrites()
    {
        var calls = 0;
        var handler = new Handler(async request =>
        {
            calls++;
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("/ui-api/settings/file-transfer", request.RequestUri!.AbsolutePath);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(7, document.RootElement.GetProperty("expectedRevision").GetInt64());
            var values = document.RootElement.GetProperty("settings");
            Assert.Equal(12, values.EnumerateObject().Count());
            Assert.Equal(long.MaxValue, values.GetProperty("uploadBytesPerSecond").GetInt64());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(Response(8)) };
        });
        using var http = new HttpClient(handler) { BaseAddress = new("https://example.test/") };
        var api = new AdminApiClient(http);
        var result = await api.UpdateFileTransferSettingsAsync(new(7, Values() with { UploadBytesPerSecond = long.MaxValue }), TestContext.Current.CancellationToken);
        Assert.Equal(8, result.PersistedRevision);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ApiClient_RevisionConflictExposesCurrentSnapshotWithoutRetry()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(Response(12)) });
        })) { BaseAddress = new("https://example.test/") };
        var exception = await Assert.ThrowsAsync<FileTransferSettingsConflictException>(() => new AdminApiClient(http).UpdateFileTransferSettingsAsync(new(7, Values()), TestContext.Current.CancellationToken));
        Assert.Equal(12, exception.Current.PersistedRevision);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ApiClient_PublicationPending503_ReturnsCommittedRevisionWithoutRetry()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = JsonContent.Create(Response(9) with { AppliedRevision = 8, Status = "Pending", PublicationError = "Publication failed." })
            });
        })) { BaseAddress = new("https://example.test/") };
        var result = await new AdminApiClient(http).UpdateFileTransferSettingsAsync(new(8, Values()), TestContext.Current.CancellationToken);
        Assert.Equal(9, result.PersistedRevision);
        Assert.Equal(8, result.AppliedRevision);
        Assert.Equal("Pending", result.Status);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ApiClient_Unrelated503_DoesNotReportSuccessfulPersistence()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = JsonContent.Create(new { message = "The upstream service is unavailable." })
        }))) { BaseAddress = new("https://example.test/") };
        await Assert.ThrowsAsync<HttpRequestException>(() => new AdminApiClient(http)
            .UpdateFileTransferSettingsAsync(new(8, Values()), TestContext.Current.CancellationToken));
    }

    private static FileTransferSettingsValuesModel Values() => new()
    {
        MaxConcurrentUploads = 4, MaxConcurrentDownloads = 20,
        UploadBytesPerSecond = 524288, DownloadBytesPerSecond = 1048577,
        MinPartSizeBytes = 1, MaxPartSizeBytes = 1048576,
        CleanupEnabled = true, CompletedTaskRetentionDays = 30, MultipartUploadSessionRetentionDays = 30,
        CleanupInitialDelay = "00:05:00", CleanupInterval = "1.00:00:00", LogLevelDefault = "Debug"
    };
    private static FileTransferSettingsConstraintsModel Constraints() => new()
    {
        MinConcurrency = 1, MaxConcurrency = int.MaxValue, MinBandwidth = 1, MaxBandwidth = long.MaxValue,
        MinPartSize = 1, MaxPartSize = long.MaxValue - 1048576, MinRetentionDays = 1, MaxRetentionDays = 365000,
        MaxDelayMilliseconds = 4294967294, MinCleanupIntervalMilliseconds = 1, LogLevels = ["Debug", "Information"]
    };
    private static FileTransferSettingsResponseModel Response(long revision) => new()
    {
        Settings = Values(), Defaults = Values(), Constraints = Constraints(), PersistedRevision = revision, AppliedRevision = revision, Status = "Applied"
    };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
