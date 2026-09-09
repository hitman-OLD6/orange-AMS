# SingleMessageEntry 基础设施子类

`ContextOperationContainer` 的静态快捷方法 `InjectMessage`/`InjectFragment` 需要将 `Message` 包装为 `ContainerEntry` 条目后走 `InjectOperation`。但决策 23 规定"骨架不定义 ContainerEntry 子类"——业务子类（如 `ConversationTurnEntry`）留给后续迁移定义。此处存在依赖矛盾：快捷方法是骨架必需的便利 API，但它们需要一个具体的 `ContainerEntry` 子类来包装消息。

解决方案：定义 `SingleMessageEntry` 作为**基础设施子类**（含 `Message` 字段），不是业务子类。它是快捷方法的必需依赖，类似于标准库提供的包装类型。业务子类（`ConversationTurnEntry`、`UserInputEntry` 等）后续迁移时定义，继承 `ContainerEntry`，与 `SingleMessageEntry` 并存不冲突。

## 考虑的替代方案

- **推迟 InjectMessage/InjectFragment 到业务子类定义后**：被否决——快捷方法是上下文贡献者编写构建逻辑时的核心便利 API，骨架阶段就应可用。推迟会迫使骨架期的贡献者手动构造条目，违反便利方法的设计意图。
- **InjectMessage/InjectFragment 用 object 或泛型参数代替 ContainerEntry**：被否决——破坏类型安全，操作类 API 统一要求 `ContainerEntry`，不应为快捷方法开特例。
- **InjectOperation 直接接收 Message 而非 ContainerEntry**：被否决——决策 23 明确"即使是单条消息也必须先包裹成容器条目再注入"，这是上下文容器定位和编辑的基本单元要求。

## 后果

- `SingleMessageEntry` 是骨架阶段唯一的 `ContainerEntry` 子类，标记为基础设施类型
- `InjectMessage`/`InjectFragment` 快捷方法依赖 `SingleMessageEntry`，骨架阶段即可使用
- 后续迁移定义业务子类（`ConversationTurnEntry` 等）时，它们与 `SingleMessageEntry` 并存，不冲突
- `SingleMessageEntry` 可能在业务子类就绪后仍保留，作为通用单消息包装的便利类型
