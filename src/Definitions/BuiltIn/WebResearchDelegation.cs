using System.Text.Json;

namespace Orange.Ams;

/// <summary>
/// 联网研究委托--联网检索、来源筛选、分析与产物落地，绑定 WebResearchRole。
/// 用于研究在线主题、收集外部信息、评估技术方案等需要联网的任务。
/// </summary>
public static class WebResearchDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "WebResearch",
        Name = "联网研究委托",
        Description = "联网研究任务。联网检索、来源筛选、交叉验证、分析摘要。可将重要但冗长的信息写入文件辅助汇报。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "WebResearchRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "WebResearchResult" },
        FormType = typeof(WebResearchForm),
        WorkflowPrompt = """
            ## 联网研究流程

            ### 第1步：明确搜索词与检索策略
            - 拆解研究主题：从 ResearchTopic 和 Questions 中提炼核心搜索词
            - 制定检索策略：3 步渐进搜索，每步 1 个主搜索词 + 2 个变体（同义词、不同表述）
            - 优先中文搜索（WebSearch，百度为主、Bing 兜底），结合英文补充（英文资源可能更全面）

            ### 第2步：渐进搜索与交叉验证
            - 宽泛搜索获取概况（主搜索词，泛搜）
            - 基于概况提取关键实体（人名/产品/术语），搜索具体信息（带引号精确匹配）
            - 交叉验证关键信息（不同来源验证同一事实，权威来源优先）
            - 注意：搜索结果中给出的 URL 链接通常是不可点击的摘要，不要尝试 FetchWebPage 访问；应直接用 WebSearch 新搜索该具体主题获取更准确信息

            ### 第3步：深度获取与阅读
            - 对权威来源页面（官方文档/学术文章/知名科技媒体）用 FetchWebPage 获取正文
            - 关键问题逐个确认，不要依赖单一来源下结论
            - 搜索无结果或结果不相关时，调整搜索词后重试

            ### 第4步：下载与落盘
            - 需要保留的网页正文、数据集等用 DownloadFile 下载到 outputs/ 目录
            - 重要但冗长的信息写入 outputs/ 文件，汇报中引用路径
            - 下载后阅读文件验证内容完整性

            ### 第5步：分析
            - 综合多来源信息，形成分析结论
            - 识别冲突信息与不确定项，标注来源

            ### 第6步：产物整理
            - 将可复用的结构化结论、链接表写入 outputs/ 文件
            - 检查产物完整性：是否覆盖全部 Questions

            ### 第7步：提交汇报
            - 调用 SubmitReport("WebResearchResult", {...}) 提交汇报
            - 汇报包含：摘要、搜索策略、来源列表（标题+URL+可信度）、分析、不确定性说明
            - 保证 WebResearchResult 的必填字段齐全

            ### 效率规则
            - 先建立整体认知，再深入细节
            - 权威来源优先（官方文档 > 学术 > 知名媒体 > 个人博客）
            - 不确定的信息标注不确定性，不编造
            - 搜索结果摘要中的 URL 不可直接访问，用新搜索获取准确信息
            """,
    };
}
