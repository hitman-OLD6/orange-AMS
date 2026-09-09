# 片段与消息密封 + owner 反向引用

`Fragment` 和 `Message` 标记为 sealed，不再允许继承，变为纯数据值。原来附着在它们上的元数据（IsError、ErrorInfo、IsMasked、OwnerRoleId、Priority 等）全部移到 owner 模块上维护。片段/消息持有 owner 反向引用（`IModule` 基接口），owner 和消息一起注入——消息注入到上下文容器时由容器设置 owner 引用。

## 考虑的替代方案

- **保留继承体系 + 元数据留在片段/消息上**：继续用 TextFragment、ScriptFragment 等子类，错误标记等留在片段字段。被否决——元数据散落在数据对象上，与 owner 模块的领域逻辑分离，且继承体系导致类型膨胀。
- **owner 强类型泛型（Fragment<TModule>）**：被否决——泛型碎片化，容器和 System 难以统一处理不同 owner 类型的片段。

## 后果

- 错误标记由 owner 模块维护字典（如 `Dictionary<Fragment, ErrorInfo>`）
- IsMasked 不再需要（遮罩变为高优先度模块的编辑操作）
- OwnerRoleId 由 ConversationModule 维护 entry→Role 映射
- Message.Priority 不再作为字段（由构建优先度 + 插入顺序决定）
- owner 引用类型为 IModule 基接口，需要时模块自行强转
