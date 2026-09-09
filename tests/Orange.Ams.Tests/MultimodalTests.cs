using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 多模态能力单元测试--验证模态接口、上下文构建、服务选择、请求编辑、归档等。
/// </summary>
public class MultimodalTests
{
    // ═══════════════════════════════════════════
    //  Mock Clients
    // ═══════════════════════════════════════════

    /// <summary>模拟视觉 client--实现 IAiServiceClient + IVisionCapable。</summary>
    private class MockVisionClient : IAiServiceClient, IVisionCapable
    {
        public string ProviderName => "mock-vision";
        public List<Message>? ReceivedMessages { get; private set; }
        public bool ApplyVisionCalled { get; private set; }
        public IReadOnlyList<ExtendedModalityEntry>? ReceivedEntries { get; private set; }

        public void Initialize(JsonElement config, string apiKey) { }

        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
        {
            ReceivedMessages = request.Messages.ToList();
            return Task.FromResult(new AiResponse("mock vision response", null, null, null));
        }

        public void ApplyVisionContent(List<Message> messages, IReadOnlyList<ExtendedModalityEntry> entries)
        {
            ApplyVisionCalled = true;
            ReceivedEntries = entries;

            foreach (var entry in entries)
            {
                for (var i = 0; i < messages.Count; i++)
                {
                    if (messages[i].Tags.Contains("modality_placeholder")
                        && messages[i].Tags.Contains(entry.ModalityGuid))
                    {
                        var fragment = new Fragment(Guid.NewGuid().ToString(), $"[image: {entry.MimeType}]");
                        var newMsg = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { fragment });
                        newMsg.Tags.Add("image_url");
                        messages[i] = newMsg;
                        break;
                    }
                }
            }
        }
    }

    /// <summary>模拟纯文本 client--仅实现 IAiServiceClient。</summary>
    private class MockTextClient : IAiServiceClient
    {
        public string ProviderName => "mock-text";

        public void Initialize(JsonElement config, string apiKey) { }

        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("text response", null, null, null));
    }

    /// <summary>测试用 Role--声明需要视觉模态。</summary>
    private static class VisionRequiredRole
    {
        public static RoleDefinition Definition { get; } = new RoleDefinition
        {
            RoleId = "VisionRequiredRole",
            Name = "测试角色（需视觉）",
            PromptText = "测试",
            AllowedDelegationTypes = new List<string>(),
            AllowedToolNames = new List<string>(),
            RequiredModalities = new List<string> { "IVisionCapable" },
        };
    }

    // ═══════════════════════════════════════════
    //  辅助方法
    // ═══════════════════════════════════════════

    private static Agent CreateAgent()
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(NoDelegationTestRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());

        return AgentBuilder.Create(options);
    }

    private static ImageContextModule RegisterImageModule(Agent agent, string? guid = null)
    {
        guid ??= Guid.NewGuid().ToString("N");
        var module = new ImageContextModule(guid, new byte[] { 1, 2, 3 }, "image/png", "/test/image.png");

        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);
        agent.ContextManager.RegisterExtendedModalityContributor(module);

        return module;
    }

    private static void UnregisterImageModule(Agent agent, ImageContextModule module)
    {
        agent.ContextManager!.UnregisterContributor(module);
        agent.ContextManager.UnregisterExtendedModalityContributor(module);
        agent.RemoveModule(module);
    }

    // ═══════════════════════════════════════════
    //  T1: 加载图片-上下文构建
    // ═══════════════════════════════════════════

    [Fact]
    public void T1_LoadImage_ContextBuild_ProducesPlaceholderMessage()
    {
        var agent = CreateAgent();
        var guid = "test-guid-001";
        RegisterImageModule(agent, guid);

        var request = agent.ContextManager!.BuildSystem!.Execute();

        var placeholder = request.Messages.FirstOrDefault(m =>
            m.Tags.Contains("modality_placeholder") && m.Tags.Contains(guid));

        Assert.NotNull(placeholder);
    }

    // ═══════════════════════════════════════════
    //  T2: 模态注册表构建
    // ═══════════════════════════════════════════

    [Fact]
    public void T2_ModalityRegistries_BuiltWithVisionKey()
    {
        var agent = CreateAgent();
        var guid = "test-guid-002";
        RegisterImageModule(agent, guid);

        var request = agent.ContextManager!.BuildSystem!.Execute();

        Assert.NotNull(request.ModalityRegistries);
        Assert.True(request.ModalityRegistries!.ContainsKey(typeof(IVisionCapable)));

        var entries = request.ModalityRegistries[typeof(IVisionCapable)];
        Assert.Single(entries);

        var entry = (ExtendedModalityEntry)entries[0];
        Assert.Equal(guid, entry.ModalityGuid);
        Assert.Equal("image/png", entry.MimeType);
    }

    // ═══════════════════════════════════════════
    //  T3: ApplyVisionContent 调用
    // ═══════════════════════════════════════════

    [Fact]
    public async Task T3_ApplyVisionContent_CalledAndPlaceholderReplaced()
    {
        var mockClient = new MockVisionClient();
        var manager = new AiServiceManager();
        manager.Register("test-vision", mockClient, 1.0, 1.0);
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false);
        Assert.NotNull(token);
        var service = manager.GetServiceByToken(token!.Value);
        Assert.NotNull(service);

        var guid = "test-guid-003";
        var entry = new ExtendedModalityEntry(
            Guid.NewGuid().ToString(), new byte[] { 1, 2, 3 }, "image/png", guid, typeof(IVisionCapable));

        // 构造含占位 message 的请求
        var placeholderFragment = new Fragment(Guid.NewGuid().ToString(), "");
        var placeholderMsg = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { placeholderFragment });
        placeholderMsg.Tags.Add("modality_placeholder");
        placeholderMsg.Tags.Add(guid);

        var registry = new Dictionary<Type, IReadOnlyList<ContainerEntry>>
        {
            [typeof(IVisionCapable)] = new List<ContainerEntry> { entry }.AsReadOnly()
        };

        var request = new AiRequest(
            new[] { placeholderMsg },
            AiRequestOptions.Default,
            null,
            registry);

        await service!.SendAsync(request, new AiRetryPolicy(), CancellationToken.None);

        Assert.True(mockClient.ApplyVisionCalled);
        Assert.NotNull(mockClient.ReceivedMessages);

        // 占位 message 应被替换为含 image_url 标签的 message
        var replacedMsg = mockClient.ReceivedMessages!.FirstOrDefault(m => m.Tags.Contains("image_url"));
        Assert.NotNull(replacedMsg);

        // 占位 message 不应再存在
        var stillPlaceholder = mockClient.ReceivedMessages!.FirstOrDefault(m =>
            m.Tags.Contains("modality_placeholder") && m.Tags.Contains(guid));
        Assert.Null(stillPlaceholder);
    }

    // ═══════════════════════════════════════════
    //  T4: GUID 匹配
    // ═══════════════════════════════════════════

    [Fact]
    public async Task T4_GUID_MatchesBetweenPlaceholderAndEntry()
    {
        var mockClient = new MockVisionClient();
        var manager = new AiServiceManager();
        manager.Register("test-vision", mockClient, 1.0, 1.0);
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false);
        Assert.NotNull(token);
        var service = manager.GetServiceByToken(token!.Value);
        Assert.NotNull(service);

        var guid = "test-guid-004";
        var entry = new ExtendedModalityEntry(
            Guid.NewGuid().ToString(), new byte[] { 1, 2, 3 }, "image/png", guid, typeof(IVisionCapable));

        var placeholderFragment = new Fragment(Guid.NewGuid().ToString(), "");
        var placeholderMsg = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { placeholderFragment });
        placeholderMsg.Tags.Add("modality_placeholder");
        placeholderMsg.Tags.Add(guid);

        var registry = new Dictionary<Type, IReadOnlyList<ContainerEntry>>
        {
            [typeof(IVisionCapable)] = new List<ContainerEntry> { entry }.AsReadOnly()
        };

        var request = new AiRequest(new[] { placeholderMsg }, AiRequestOptions.Default, null, registry);

        await service!.SendAsync(request, new AiRetryPolicy(), CancellationToken.None);

        Assert.NotNull(mockClient.ReceivedEntries);
        Assert.Single(mockClient.ReceivedEntries!);
        Assert.Equal(guid, mockClient.ReceivedEntries![0].ModalityGuid);
    }

    // ═══════════════════════════════════════════
    //  T5: 服务过滤-有视觉能力
    // ═══════════════════════════════════════════

    [Fact]
    public void T5_AcquireToken_VisionCapable_ServiceSelected()
    {
        var manager = new AiServiceManager();
        manager.Register("vision-svc", new MockVisionClient(), 0.8, 0.5);

        var requiredModalities = new HashSet<Type> { typeof(IVisionCapable) };
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false, requiredModalities);
        var service = token is null ? null : manager.GetServiceByToken(token.Value);

        Assert.NotNull(service);
        Assert.Equal("vision-svc", service!.ServiceId);
    }

    // ═══════════════════════════════════════════
    //  T6: 服务过滤-无视觉能力
    // ═══════════════════════════════════════════

    [Fact]
    public void T6_AcquireToken_TextOnly_ServiceFiltered()
    {
        var manager = new AiServiceManager();
        manager.Register("text-svc", new MockTextClient(), 0.8, 0.5);

        var requiredModalities = new HashSet<Type> { typeof(IVisionCapable) };
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false, requiredModalities);

        Assert.Null(token);
    }

    // ═══════════════════════════════════════════
    //  T7: 硬失败
    // ═══════════════════════════════════════════

    [Fact]
    public void T7_AcquireToken_AllVisionServicesUnavailable_ReturnsNull()
    {
        var manager = new AiServiceManager();
        manager.Register("vision-svc", new MockVisionClient(), 0.8, 0.5);
        manager.SetPermanentlyUnavailable("vision-svc");

        var requiredModalities = new HashSet<Type> { typeof(IVisionCapable) };
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false, requiredModalities);

        Assert.Null(token);
    }

    // ═══════════════════════════════════════════
    //  T8: 向后兼容
    // ═══════════════════════════════════════════

    [Fact]
    public void T8_BackwardCompat_NoModalityRegistries_NullAndNoFiltering()
    {
        var manager = new AiServiceManager();
        manager.Register("text-svc", new MockTextClient(), 0.8, 0.5);

        // 无模态注册表的请求
        var request = new AiRequest(
            new[] { new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { new Fragment("f1", "hello") }) },
            AiRequestOptions.Default);

        Assert.Null(request.ModalityRegistries);

        // 无模态过滤 -> 纯文本服务被选中
        var token = manager.AcquireToken("role-1", "agent-1", RoutingKeyword.Value, false);
        Assert.NotNull(token);
        var service = manager.GetServiceByToken(token!.Value);
        Assert.NotNull(service);
        Assert.Equal("text-svc", service!.ServiceId);
    }

    // ═══════════════════════════════════════════
    //  T9: CloseImage 注销
    // ═══════════════════════════════════════════

    [Fact]
    public void T9_CloseImage_UnregistersFromExtendedContributors()
    {
        var agent = CreateAgent();
        var module = RegisterImageModule(agent, "test-guid-009");

        // 注册后应存在
        Assert.Contains(agent.ContextManager!.GetExtendedModalityContributors(), c => c == module);

        UnregisterImageModule(agent, module);

        // 注销后不应存在
        Assert.DoesNotContain(agent.ContextManager!.GetExtendedModalityContributors(), c => c == module);

        // 后续构建无占位 message
        var request = agent.ContextManager!.BuildSystem!.Execute();
        var placeholder = request.Messages.FirstOrDefault(m => m.Tags.Contains("modality_placeholder"));
        Assert.Null(placeholder);
    }

    // ═══════════════════════════════════════════
    //  T10: Role 声明过滤
    // ═══════════════════════════════════════════

    [Fact]
    public void T10_RoleRequiredModalities_FilterAppliedWithoutRegistry()
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(VisionRequiredRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);

        // 无模态注册表的请求
        var request = new AiRequest(
            new[] { new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { new Fragment("f1", "hello") }) },
            AiRequestOptions.Default);

        var context = agent.AiService!.SelectionSystem!.BuildContext(request);

        // RequiredModalities 应从 Role 声明中获取
        Assert.NotNull(context.RequiredModalities);
        Assert.Contains(typeof(IVisionCapable), context.RequiredModalities!);
    }

    // ═══════════════════════════════════════════
    //  T11: 多图片共存
    // ═══════════════════════════════════════════

    [Fact]
    public void T11_MultipleImages_TwoEntriesAndTwoPlaceholders()
    {
        var agent = CreateAgent();
        var guid1 = "test-guid-011a";
        var guid2 = "test-guid-011b";
        RegisterImageModule(agent, guid1);
        RegisterImageModule(agent, guid2);

        var request = agent.ContextManager!.BuildSystem!.Execute();

        // 模态注册表含两条 entry
        Assert.NotNull(request.ModalityRegistries);
        var entries = request.ModalityRegistries![typeof(IVisionCapable)];
        Assert.Equal(2, entries.Count);

        // 两个占位 message 在 messages 中
        var placeholders = request.Messages
            .Where(m => m.Tags.Contains("modality_placeholder"))
            .ToList();
        Assert.Equal(2, placeholders.Count);

        var guids = placeholders.SelectMany(m => m.Tags.Where(t => t != "modality_placeholder" && t != "modality_vision")).ToHashSet();
        Assert.Contains(guid1, guids);
        Assert.Contains(guid2, guids);
    }

    // ═══════════════════════════════════════════
    //  T12: 归档/读档
    // ═══════════════════════════════════════════

    [Fact]
    public void T12_ArchiveRestore_ImageContextModule_PreservesData()
    {
        var originalGuid = "test-guid-012";
        var originalData = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var originalMime = "image/png";
        var originalPath = "/test/photo.png";

        // 需要注册到 Agent 才能序列化（InstanceId 依赖 Owner）
        var agent = CreateAgent();
        var module = new ImageContextModule(originalGuid, originalData, originalMime, originalPath);
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);
        agent.ContextManager.RegisterExtendedModalityContributor(module);

        // 序列化
        var json = module.Serialize();

        // 反序列化到新实例
        var restored = new ImageContextModule();
        restored.Deserialize(json);

        Assert.Equal(originalGuid, restored.ModalityGuid);
        Assert.Equal(originalMime, restored.MimeType);
        Assert.Equal(originalPath, restored.FilePath);
        Assert.Equal(originalData, restored.ImageData);

        // 清理
        UnregisterImageModule(agent, module);
    }
}
