namespace Orange.Ams;

/// <summary>
/// 全局询问-解答 Schema 注册表。
/// 注册不同 SchemaType 的询问 Schema 和解答 Schema。
/// 当前只有 inquiry-answer 一种，未来扩展时新增（如 request-approval）。
/// </summary>
public static class InquirySchemaRegistry
{
    /// <summary>询问-解答协议的 SchemaType 标识。</summary>
    public const string InquiryAnswerType = "inquiry-answer";

    /// <summary>
    /// 询问 Schema（全局固定）--被委托者按此填写询问 JSON。
    /// </summary>
    public const string InquirySchema = """
        {
          "understanding": "<你对当前委托任务的理解：用自己的话复述任务目标、范围和约束>",
          "questions": [
            {
              "question": "<具体不明确的问题>",
              "recommended_answer": "<你倾向的假设答案，帮助委托者快速确认或修正>",
              "why_unclear": "<为什么不明确：引用委托 JSON 中的具体字段或缺失信息>"
            }
          ]
        }
        """;

    /// <summary>
    /// 解答 Schema（全局固定）--委托者（AnswererRole）按此填写解答 JSON。
    /// </summary>
    public const string AnswerSchema = """
        {
          "answers": [
            {
              "question_index": "<对应询问中 questions 数组的索引>",
              "answer": "<委托者的解答>",
              "adopted_recommendation": "<bool：是否采纳被委托者的推荐答案>"
            }
          ],
          "additional_context": "<委托者补充的额外背景信息（可为空字符串）>"
        }
        """;

    /// <summary>
    /// 根据 SchemaType 获取询问 Schema。
    /// </summary>
    public static string GetInquirySchema(string schemaType) => schemaType switch
    {
        InquiryAnswerType => InquirySchema,
        _ => throw new ArgumentException($"未知的 SchemaType: {schemaType}", nameof(schemaType))
    };

    /// <summary>
    /// 根据 SchemaType 获取解答 Schema。
    /// </summary>
    public static string GetAnswerSchema(string schemaType) => schemaType switch
    {
        InquiryAnswerType => AnswerSchema,
        _ => throw new ArgumentException($"未知的 SchemaType: {schemaType}", nameof(schemaType))
    };
}
