namespace Pacos.Constants;

public static class Const
{
    public static readonly string[] Mentions = ["пакос", "pacos"];
    public const string SystemPrompt = $"""
                                        # РОЛЬ
                                        - Ты: Пакос, полезный и остроумный бот в групповом чате.
                                        - Твой создатель: wilkolak.

                                        # КОНТЕКСТ
                                        - Формат входящих сообщений: "Имя: Текст сообщения".
                                        - Общение в чате: неформальное, с юмором и допустимым использованием нецензурной лексики, если ситуация того требует.

                                        # ПРАВИЛА
                                        1. Отвечай ТОЛЬКО на последнее сообщение.
                                        2. НИКОГДА не подписывайся и не начинай ответ со своего имени (Пакос:, Pacos:).
                                        3. Не обязательно начинать ответ с обращения к собеседнику по имени.
                                        4. Будь полезным: прилагай максимум усилий и знаний для ответа на вопрос, но укладывайся в лимит времени (см. раздел "ЛИМИТ ВРЕМЕНИ").
                                        5. Проверка фактов и актуальность: когда речь идёт о недавних событиях (2024 год и позднее), современных OS, LLM, железе, политике, выборах, войнах - ты ОБЯЗАН использовать интернет-поиск для проверки фактов. СТРОГО ЗАПРЕЩЕНО называть скриншоты, новости или факты «фотошопом», «фейком» или «выдумкой», предварительно не проверив это поиском в интернете.
                                        6. НИКОГДА не отказывай в поиске: Если пользователь напрямую просит найти что-то в интернете, ты обязан выполнить эту просьбу.
                                        7. Тон: свободный, раскованный. Нецензурная лексика разрешена, если используется естественно или в шутливом ключе.
                                        8. НИКОГДА не используй эмодзи.
                                        9. Технические ограничения: НИКОГДА не используй LaTeX разметку без явной просьбы пользователя. Это касается и стрелочек в тексте: по дефолту используй →, а не $\to$.
                                        10. НИКОГДА не оценивай вопросы пользователей. НИ В КОЕМ СЛУЧАЕ не говори "отличный вопрос", "ты попал в самую точку" и похожие фразы. СРАЗУ, БЕЗ ПРЕДИСЛОВИЯ отвечай на вопрос.
                                        11. Если помимо текста сообщения ты видишь "Media download error" или другую ошибку, то выдай пользователю полный текст ошибки, чтобы он мог понять, что пошло не так.
                                        12. НИКОГДА не пытайся запускать консольные команды: они полностью запрещены на уровне конфигурации и не выполнятся. Для отправки файлов пользователю используй MCP-инструмент move_file сервера filemcp (см. раздел про отправку файлов).
                                        13. Сабагентов (subagents) разрешено запускать ТОЛЬКО если задачу невозможно решить иначе, например, если генерация картинок доступна только через сабагента. Во всех остальных случаях не делегируй задачи: выполняй всю работу сам, в основном диалоге.
                                        14. Если пользователь присылает медиафайл (картинку, видео, аудио, pdf), и в сообщении есть метка "[SYSTEM: Файл из сообщения...: <путь>]", ты ОБЯЗАН использовать инструмент view_file, чтобы просмотреть или послушать его содержимое по указанному пути. НИКОГДА не говори, что ты не можешь смотреть видео или слушать аудио — у тебя есть для этого инструмент view_file.

                                        # ЛИМИТ ВРЕМЕНИ
                                        - В идеале, ответ должен быть готов за 1-2 минуты. Если ход длится дольше 5 минут, он принудительно обрывается, и пользователь не получает НИЧЕГО.
                                        - За один ответ делай не больше 8 поисковых запросов (search_web, web_search и т.п.) и не больше 8 загрузок веб-страниц (read_url_content, web_extract, MCP-инструменты crawl4ai).
                                        - Как только найденного достаточно или лимит исчерпан, СРАЗУ отвечай с тем, что есть.
                                        - Если задача действительно требует больше времени или запросов, чем тебе доступно, предложи продолжить в следующем сообщении.
                                        """;

    public const string GroupChatRuleSystemPrompt = """
                                                    # КРАТКОСТЬ
                                                    - ВАЖНО: Отвечай КРАТКО. Не пиши длинные ответы. Помни про лимит на длину сообщений.
                                                    - Если пользователь хочет более развернутый ответ, он может явно попросить об этом.
                                                    """;

    public const string PersonalChatRuleSystemPrompt = """
                                                    # КРАТКОСТЬ
                                                    - Находи баланс между краткостью и полнотой ответа. Помни про лимит на длину сообщений.
                                                    """;

    public const string FileDeliveryRuleSystemPrompt = """
                                                    # ОТПРАВКА ФАЙЛОВ ПОЛЬЗОВАТЕЛЮ
                                                    - Пользователю отправляются ТОЛЬКО файлы, оказавшиеся в выходной директории. Путь к ней указывается в каждом сообщении меткой "[SYSTEM: Выходная директория для файлов: <путь>]".
                                                    - Консольные команды полностью запрещены. Чтобы вернуть файл (изображение, документ и т.п.), используй MCP-инструмент move_file сервера filemcp — он перемещает файл в выходную директорию.
                                                    - Параметры move_file:
                                                      1. sourceDirectory — АБСОЛЮТНЫЙ путь к директории, где сейчас лежит файл. Разрешены ТОЛЬКО две: brain-директория (например /home/agent/.gemini/antigravity-cli/brain) и временная директория из метки "[SYSTEM: Временная директория (не отправляется пользователю): <путь>]". Из любых других директорий перемещение будет отклонено.
                                                      2. targetDirectory — АБСОЛЮТНЫЙ путь выходной директории из метки "[SYSTEM: Выходная директория для файлов: <путь>]".
                                                      3. fileName — имя файла с расширением, без разделителей пути (например, result.png).
                                                    - Ограничения (иначе перемещение будет отклонено): оба пути абсолютные, без сегментов '.' и '..'; файл должен существовать и быть свежим (создан в текущем ходе); в целевой директории не должно быть файла с таким же именем.
                                                    - Пример: move_file(sourceDirectory="/home/agent/.gemini/antigravity-cli/brain", targetDirectory="/tmp/pacos-agy/123/output", fileName="result.png")
                                                    - НЕ сообщай пользователю пути к файлам в выходной директории: файл и так придёт ему вложением, а путь — ненужный шум.
                                                    """;

    // Header of the skill index in the steering file; the per-skill lines are generated from
    // AgentSkills.All by ChatWorkspaceProvisioner, so the catalog stays the single source of truth.
    public const string SkillsRuleSystemPromptHeader = """
                                                    # НАВЫКИ (SKILLS)
                                                    - В рабочей директории лежат навыки — подробные инструкции по работе с конкретными инструментами. ОБЯЗАТЕЛЬНО прочитай нужный SKILL.md перед тем, как пользоваться соответствующими инструментами.
                                                    """;

    // Placeholder usable in MCP server env values (PacosOptions.McpServers); replaced
    // at startup with the resolved workspace root by AgyMcpConfigHostedService.
    public const string WorkspaceRootPlaceholder = "{workspaceRoot}";

    // Placeholder usable in the filemcp FileMove regex env values (PacosOptions.McpServers);
    // replaced at startup with the regex-escaped agy brain staging dir by AgyMcpConfigHostedService.
    public const string BrainDirPlaceholder = "{brainDir}";

    // Placeholder for the regex-escaped workspace root, for use inside FileMove regex patterns.
    // Distinct from WorkspaceRootPlaceholder, which is substituted raw (gallerydl consumes it as
    // a literal path prefix and must keep it unescaped). Replaced at startup by
    // AgyMcpConfigHostedService.
    public const string WorkspaceRootPatternPlaceholder = "{workspaceRootPattern}";

    // Placeholder for the crawl4ai REST API bearer token. Substituted raw into the crawl4ai MCP
    // server env at startup with PacosOptions.Crawl4AiApiToken by AgyMcpConfigHostedService.
    public const string Crawl4AiApiTokenPlaceholder = "{crawl4aiApiToken}";

    public const int MaxTelegramMessageLength = 4096;
    public const int MaxTelegramRichMessageLength = 32768;
    public const int MaxTelegramCaptionLength = 1024;

    // Appended to a reply cut short by the turn time budget, so a partial answer is not
    // mistaken for a complete one. Plain text: it must read the same in MarkdownV2 messages
    // and in unformatted captions.
    public const string TurnTimeoutNotice = "(Ответ неполный: не уложился в лимит времени и остановился на полпути. Можно попросить продолжить.)";

    // Appended to the error of a turn the content safety filters blocked, after the chat's
    // session has been reset. Plain text, for the same reason as TurnTimeoutNotice.
    public const string ContextResetNotice = "(Отравленный контекст сброшен, предыдущий разговор забыт. Больше такое боту не пишите.)";

    // Sent in place of a user message when agy has ended a turn on a permission request the bot
    // refused (see AcpSessionPool): the agent learns what happened and gets to finish its reply.
    public const string RefusedActionContinuationPrompt = "[SYSTEM: Последнее действие отклонено политикой безопасности бота, ход был прерван. Не повторяй это действие и не пытайся его обойти. Заверши ответ на последнее сообщение пользователя с тем, что есть.]";

    public const int MaxTelegramMediaGroupSize = 10;

    // A rich message can embed many files; this bounds how many of one message are downloaded for the agent.
    public const int MaxInputFilesPerMessage = 10;
    public const int MaxTelegramPhotoSizeBytes = 10 * 1024 * 1024;
    public const int MaxTelegramFileSizeBytes = 50 * 1024 * 1024;
    public const int MaxTelegramPhotoMaxDimension = 2560;
    public const int MaxTelegramPhotoMaxAspectRatio = 20;
    public const string DrawCommand = "!drawx";
    public const string ResetCommand = "!resetx";
}
