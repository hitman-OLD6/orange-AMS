namespace Orange.Ams;

/// <summary>
/// 委托分类——区分委托和汇报的两种类型。
/// </summary>
public enum DelegationCategory
{
    /// <summary>交付型委托：描述"要什么"，交付型汇报提供所要的东西。</summary>
    Delivery,

    /// <summary>操作型委托：描述"要怎么做"，操作型汇报提供验证结果的方式。</summary>
    Operation,
}
