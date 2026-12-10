# Пример обмена v1

Пользователь передаёт заголовок `Authorization: Bearer <ALICE_TOKEN>`. Сервис платформы на стенде принимает отдельный PLATFORM_TOKEN. Точные типы запросов и ответов перечислены в двух соседних OpenAPI-файлах.

**Запуск** — POST /v1/agents/project-editor/runs

```json
{"sessionId":"defense","taskId":"check-p17","prompt":"Найди руководителя P-17 по протоколу и предложи заполнить карточку."}
```

Ответ Run содержит scope (agentId, userId, sessionId, taskId, runId), версию конфигурации, модель, статус, elapsedMs и proposalId либо error. Для просмотра используйте GET /v1/runs/{runId}. Модель может завершиться с бизнес-статусом Failed в теле успешного HTTP-ответа.

**Поиск протоколов** — POST /v1/query тестовой платформы

```json
{"language":"metaquery-v1","expression":"for $d in related($project, 'protocol') return $d","projectId":"P-17"}
```

Ответ — массив `["D-9"]`. GET /v1/objects/D-9 возвращает текст протокола с версией. Источник и проект фиксируются внутри сервера, модель передаёт предложенный teacherId и причину.

**Решение** — POST /v1/proposals/{proposalId}/decision

```json
{"action":"approve"}
```

Ответ содержит status=Applied, decidedBy, decidedAt и appliedVersion=2. При отклонении передайте reject. Ошибка устаревшей версии — HTTP 409 с телом `{"code":"version_conflict"}`. Прочитать предметный результат можно по GET /v1/objects/P-17. Для полного вызова из терминала используется [демонстрационный клиент](../../scripts/demo.py).

**Вопрос в новой сессии** — POST /v1/agents/project-editor/runs

```json
{"sessionId":"second-session","taskId":"ask-owner","mode":"recall","prompt":"Кто руководит P-17 и в каком протоколе это указано?"}
```

В режиме recall модель получает подтверждённые факты текущего пользователя и агента. Ответ содержит answer.text и answer.contextSources. Список собственных запусков доступен через GET /v1/runs.

В [примере живого обмена](p17-exchange.json) приведены предложение, его источник, версия изменённой карточки и ответ локальной модели на повторный вопрос.
