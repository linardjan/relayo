-- Фейковые данные тестовой БД Usedesk для проверки импорта (tools/checks/usedesk-import.cjs).
-- Наша компания — 7, компания 8 — чужая (её данные импорт не должен видеть).
-- Токены и пароли — явно фейковые.
SET SESSION sql_mode = '';
SET NAMES utf8mb4;

-- Группы: 1 и 2 — живые (у 2 своё рабочее время и закрытые персональные данные), 3 — удалённая, 4 — демо,
-- 5 — то же имя, что у 1, другим регистром (у нас имя уникально без учёта регистра), 9 — чужой компании.
INSERT INTO user_groups (id, name, company_id, deleted, deleted_at, custom_working_time, is_demo, client_personal_data_access) VALUES
  (1, 'Поддержка', 7, 0, '2000-01-01', 0, 0, 1),
  (2, 'Продажи', 7, 0, '2000-01-01', 1, 0, 0),
  (3, 'Старый отдел', 7, 1, '2024-05-01', 0, 0, 1),
  (4, 'Демо', 7, 0, '2000-01-01', 0, 1, 1),
  (5, 'поддержка', 7, 0, '2000-01-01', 0, 0, 1),
  (9, 'Чужая группа', 8, 0, '2000-01-01', 0, 0, 1);

INSERT INTO users (id, email, password, name, position, phone, role, company_id, lang, status, deleted, use_signature, user_group_id, default_group) VALUES
  (101, 'anna.ivanova@example.test', 'x', 'Анна', 'Старший оператор', '+7 900 000-00-01', 'admin', 7, 'ru', 1, 0, '', 1, 2),
  (102, 'boris.petrov@example.test', 'x', 'Борис', NULL, NULL, 'employee', 7, 'ru', 1, 1, '', 2, NULL),
  (103, 'vera.smirnova@example.test', 'x', 'Вера', 'Оператор', NULL, 'employee', 7, 'en', 1, 0, '', 3, 0),
  (104, 'support@usedesk.example', 'x', 'Usedesk Support', NULL, NULL, 'support', 7, 'ru', 1, 0, '', NULL, NULL),
  (105, 'bot@example.test', 'x', 'Бот', NULL, NULL, 'bot', 7, 'ru', 1, 0, '', NULL, NULL),
  (201, 'other@example.test', 'x', 'Чужой', NULL, NULL, 'admin', 8, 'ru', 1, 0, '', 9, 9);

INSERT INTO users_guid_migration (original_id, duplicate_guid) VALUES
  (101, '3f2504e0-4f89-11d3-9a0c-0305e82c3301');

INSERT INTO company_email_channels
  (id, name, incoming_connection, outgoing_connection, imap_host, imap_port, imap_username, imap_password, imap_encrypted,
   from_name, from_email, smtp_host, smtp_port, smtp_username, smtp_password, smtp_encrypted, company_id, type, quotes, deleted, main_email)
VALUES
  (10, 'Почта поддержки', 'external', 'external', 'imap.example.test', 993, 'support@example.test', 'fake-imap-password', 'ssl',
   'Поддержка', 'support@example.test', 'smtp.example.test', 587, 'support@example.test', 'fake-smtp-password', 'tls', 7, 'email', 1, 0, 'support@example.test'),
  (11, 'Чат на сайте', 'internal', 'internal', NULL, NULL, NULL, NULL, '', '', NULL, NULL, NULL, NULL, NULL, '', 7, 'chat', 0, 0, NULL),
  (12, 'Telegram-бот', 'internal', 'internal', NULL, NULL, NULL, NULL, '', '', NULL, NULL, NULL, NULL, NULL, '', 7, 'telegram', 0, 0, NULL),
  (13, 'WhatsApp поддержки', 'internal', 'internal', NULL, NULL, NULL, NULL, '', '', NULL, NULL, NULL, NULL, NULL, '', 7, 'whatsapp', 0, 0, NULL),
  (14, 'Старая почта', 'external', 'external', 'imap.old.example.test', 143, 'old', 'fake-old-password', 'tls',
   'Old', 'old@example.test', 'smtp.old.example.test', 25, 'old', 'fake-old-password', '', 7, 'email', 0, 1, NULL),
  (15, 'Внутренняя почта', 'internal', 'internal', NULL, NULL, NULL, NULL, '', 'Inner', 'inner@example.test', NULL, NULL, NULL, NULL, '', 7, 'email', 1, 0, NULL),
  (20, 'Чужой канал', 'external', 'external', 'imap.other.example.test', 993, 'x@other.example.test', 'fake', 'ssl',
   'X', 'x@other.example.test', 'smtp.other.example.test', 465, 'x@other.example.test', 'fake', 'ssl', 8, 'email', 1, 0, NULL);

INSERT INTO telegram_settings (id, token, channel_id, company_id) VALUES
  (1, '123456:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA', '12', 7),
  (2, '654321:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB', '20', 8);

INSERT INTO pact_settings (id, channel_id, company_id, is_active, provider_type, account_name, group_chats, deleted_at) VALUES
  (1, 13, 7, 1, 'whatsapp', 'Support WA', 0, NULL),
  (2, 13, 7, 0, 'whatsapp', 'Removed WA', 0, '2025-01-01 00:00:00');

INSERT INTO usedesk_widget
  (id, company_id, company_email_channel_id, title, color, attachment, z_index, language, badge_text, badge_text_color, badge_color,
   badge_font_size, aligment, button_color, main_icon, powered_by, custom_fields, operator_name, name, show_tooltip_type, hide_when_clicked_outside)
VALUES
  (1, 7, 11, 'Напишите нам', '#32a8d9', 1, 1050, 'RU', '<b>Нужна помощь?</b>', '#ffffff', '#ff7048',
   14, 'left', '#ff7048', '', '', '[]', 'Поддержка', 'Виджет магазина', 1, 0),
  (2, 8, 20, 'Other', '#000000', 1, 1050, 'EN', NULL, NULL, NULL, 12, 'right', NULL, '', '', '[]', NULL, 'Чужой виджет', 0, 1);

INSERT INTO messenger_settings (id, company_id, facebook_url, vk_url, viber_url, tg_url, channel_id, active_json) VALUES
  (1, 7, '', 'https://vk.com/example', 'viber://chat?number=79990000000', 'https://t.me/relayo_fake_bot', 11,
   '[{"type":"CHAT_CALLBACK_FORM"},{"type":"TG","externalLink":"https://t.me/relayo_fake_bot"},{"type":"WHATSAPP","externalLink":"79990000000"},{"type":"VK"},{"type":"VIBER"}]');

-- Правила. Порядок применения — position, затем id: 302, 303, 301, 304.
-- 301 переносится целиком (после виджета канала 11), 302 — выключенным (доп. поле и теги), 303 — таймер с назначением
-- (после сотрудника 101), 304 выключен в Usedesk, 305 удалён, 306 — чужой компании.
INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (301, 7, 'Автоответ про оплату', '<p>Отвечает в чате сайта</p>', 1, 0, 2, 1, 1, 0, 0),
  (302, 7, 'Бот выбора языка', NULL, 1, 0, 1, 0, 1, 0, 0),
  (303, 7, 'Клиент ждёт 15 минут', NULL, 1, 0, 1, 0, 1, 1, 0),
  (304, 7, 'Закрытие — VIP', NULL, 0, 0, 3, 0, 1, 0, 0),
  (305, 7, 'Удалённое', NULL, 1, 0, 0, 0, 1, 0, 1),
  (306, 8, 'Чужое правило', NULL, 1, 0, 0, 0, 1, 0, 0);

INSERT INTO trigger_targets (trigger_id, `boolean`, target, `condition`, value, new_value) VALUES
  (301, 'and', 'message_from_client', NULL, NULL, NULL),
  (302, 'and', 'message_from_client', NULL, NULL, NULL),
  (303, 'and', 'last_client_commented_at', 'datetime_more_than', '15м', NULL),
  (304, 'and', 'ticket_changed', 'status_id', '__no_value__', '3'),
  (305, 'and', 'message_from_client', NULL, NULL, NULL),
  (306, 'and', 'message_from_client', NULL, NULL, NULL);

INSERT INTO trigger_conditions (trigger_id, `boolean`, target, target_subtype, `condition`, value) VALUES
  (301, 'and', 'channel', NULL, 'equals', '11'),
  (301, 'or', 'comment', NULL, 'text_contains', 'оплата'),
  (301, 'or', 'comment', NULL, 'text_contains', 'платёж'),
  (302, 'and', 'ticket_field__55', NULL, 'ticket_field_equals', '420'),
  (303, 'and', 'group', NULL, 'group_equals', '1');

INSERT INTO trigger_actions (trigger_id, action, value, post_body) VALUES
  (301, 'create_comment', '<p>Здравствуйте!</p><p>Проверим оплату и ответим.</p>', NULL),
  (301, 'update_status', '6', NULL),
  (302, 'add_tags', 'ru', NULL),
  (302, 'create_comment', 'Выберите язык / Choose a language', NULL),
  (303, 'update_assignee', '101', NULL),
  (303, 'create_private_comment', 'Клиент ждёт ответа больше 15 минут', NULL),
  (304, 'client_vip', '1', NULL),
  (306, 'create_comment', 'Чужое', NULL);

-- Доп. поля. 55 — список (вариант 422 удалён, 423 скрытый), 56 — связанный список под 55, только для виджета
-- канала 11 (условие на тег пропускается), 57 — текст с маской, «нельзя редактировать» (api), 58 — флажок только для правил, 59 удалено,
-- 60 — чужой компании.
INSERT INTO ticket_fields (id, company_id, ticket_field_type_id, name, parent_field_id, required, add_tag, hidden, api, mask, sort, active, deleted) VALUES
  (55, 7, 2, 'Тематики бота', NULL, 1, 1, 0, 0, NULL, 1, 1, 0),
  (56, 7, 4, 'Подтема', 55, 0, 1, 0, 0, NULL, 2, 1, 0),
  (57, 7, 1, 'Номер договора', NULL, 0, 0, 0, 1, '99/99', 3, 1, 0),
  (58, 7, 3, 'Проверено ботом', NULL, 0, 0, 1, 0, NULL, 4, 1, 0),
  (59, 7, 1, 'Удалённое поле', NULL, 0, 0, 0, 0, NULL, 5, 1, 1),
  (60, 8, 1, 'Чужое поле', NULL, 0, 0, 0, 0, NULL, 1, 1, 0);

INSERT INTO ticket_field_options (id, ticket_field_id, value, `order`, deleted_at, hidden) VALUES
  (420, 55, 'Выбор языка', 1, NULL, 0),
  (421, 55, 'Оплата', 2, NULL, 0),
  (422, 55, 'Старая тема', 3, '2025-01-01 00:00:00', 0),
  (423, 55, 'Только для бота', 4, NULL, 1),
  (430, 56, 'Перевод на другое ГЕО', 1, NULL, 0),
  (431, 56, 'Возврат', 2, NULL, 0);

INSERT INTO ticket_field_conditions (ticket_field_id, `boolean`, target, `condition`, value) VALUES
  (56, 'and', 'channel', 'equals', '11'),
  (56, 'and', 'tag', 'equals', 'vip');

-- Правила с доп. полями: 307 — «тема стала Оплата» → флажок и заметка; 308 — как правило #95 на проде:
-- сообщение клиента при отмеченном флажке; 309 — назначить группу 1 и тему; 310 — распределение (JSON и сотрудники групп).
INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (307, 7, 'Тема — оплата', NULL, 1, 0, 4, 0, 1, 0, 0),
  (308, 7, 'Проверено ботом', NULL, 1, 0, 5, 0, 1, 0, 0);

INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (309, 7, 'В группу поддержки', NULL, 1, 0, 6, 0, 1, 0, 0),
  (310, 7, 'Распределение', NULL, 1, 0, 7, 0, 1, 0, 0);

INSERT INTO trigger_targets (trigger_id, `boolean`, target, `condition`, value, new_value) VALUES
  (309, 'and', 'message_from_client', NULL, NULL, NULL),
  (310, 'and', 'message_from_client', NULL, NULL, NULL),
  (307, 'and', 'ticket_changed', 'ticket_field__55', '__no_value__', '421'),
  (308, 'and', 'message_from_client', 'ticket_field__58', NULL, '1');

INSERT INTO trigger_actions (trigger_id, action, value, post_body) VALUES
  (307, 'ticket_field__58', '1', NULL),
  (307, 'create_private_comment', 'Клиент спрашивает об оплате', NULL),
  (308, 'create_private_comment', 'Бот уже проверил', NULL),
  (309, 'update_assignee', 'group-1', NULL),
  (309, 'update_subject', 'Чат {ticket.number}', NULL),
  (310, 'assign_free_agent_online', '{"value":"group-1","distribution_queue_enabled":false}', NULL),
  (310, 'assign_next_agent_online', 'group-1_user-101,group-1_user-102,', NULL);

-- HTTP-запросы: 311 — в Google Apps Script (переносится, ссылка на тикет → {ticket.url}), 312 — в API Usedesk
-- (переносится выключенным).
INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (311, 7, 'В таблицу', NULL, 1, 0, 8, 0, 1, 0, 0),
  (312, 7, 'Через API Usedesk', NULL, 1, 0, 9, 0, 1, 0, 0);
INSERT INTO trigger_targets (trigger_id, `boolean`, target, `condition`, value, new_value) VALUES
  (311, 'and', 'message_from_client', NULL, NULL, NULL),
  (312, 'and', 'message_from_client', NULL, NULL, NULL);
INSERT INTO trigger_actions (trigger_id, action, value, post_body) VALUES
  (311, 'post_query', '{"url":"https://script.google.com/macros/s/fake-script-id/exec","data":{"Ссылка на обращение":"https://secure.usedesk.ru/tickets/{{ticket_id}}","ФИО оператора":"{{user_name}}"}}', NULL),
  (312, 'post_query', '{"url":"https://usedesk.example/uapi/update_ticket","data":{"api_token":"fake-token","ticket_id":"{{ticket_id}}","priority":"high"},"headers":["Content-Type: application/json"]}', NULL);

-- SLA (2.16). Справочники — как на проде. Политики: 1 — по умолчанию; 2 — «VIP» в рабочем времени, с каналом
-- (наследие), целью без приоритета и повтором цели; 3 — выключена; 4 — удалена; 5 — чужой компании.
INSERT INTO sla_option_types (id, `key`) VALUES (1, 'first_reply_time'), (2, 'next_reply_time'), (3, 'close_time');
INSERT INTO sla_priorities (id, `key`) VALUES (1, 'low'), (2, 'medium'), (3, 'urgent'), (4, 'extreme');
INSERT INTO sla (id, company_id, channel_id, use_work_time, is_filled, count_private_comments, name, `default`, enabled, by_assignee, sort, deleted) VALUES
  (1, 7, NULL, 0, 1, 0, 'Стандарт', 1, 1, 0, 1, 0),
  (2, 7, 11, 1, 1, 1, 'VIP', 0, 1, 1, 2, 0),
  (3, 7, NULL, 0, 0, 0, 'Черновик', 0, 0, 0, 3, 0),
  (4, 7, NULL, 0, 1, 0, 'Старая', 0, 1, 0, 0, 1),
  (5, 8, NULL, 0, 1, 0, 'Чужая', 1, 1, 0, 1, 0);
INSERT INTO sla_options (sla_id, sla_option_type_id, priority_id, value) VALUES
  (1, 1, 1, 1200), (1, 1, 2, 600), (1, 1, 3, 420), (1, 1, 4, 180),
  (1, 2, 1, 600), (1, 2, 2, 300), (1, 2, 3, 180), (1, 2, 4, 0),
  (1, 3, 2, 86400),
  (2, 1, 2, 60), (2, 1, 2, 120), (2, 2, 2, 180), (2, 3, NULL, 3600),
  (4, 1, 2, 900),
  (5, 1, 2, 60);

-- Правила с SLA: 313 — ставит политику VIP (id числом, как на проде), если ещё не она; 314 — за 10 минут до срока
-- (в рабочем времени); 315 — через час после нарушения, только у VIP, ставит политику из JSON (как в коде Usedesk);
-- 316 — «до нарушения больше N» (Usedesk такое не планирует) — выключенным.
INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (313, 7, 'VIP — своя политика', NULL, 1, 0, 10, 0, 1, 0, 0),
  (314, 7, 'Скоро нарушение SLA', NULL, 1, 0, 11, 0, 1, 1, 0),
  (315, 7, 'SLA VIP нарушен', NULL, 1, 0, 12, 0, 1, 1, 0),
  (316, 7, 'SLA — неверная пара', NULL, 1, 0, 13, 0, 1, 1, 0);
INSERT INTO trigger_targets (trigger_id, `boolean`, target, `condition`, value, new_value) VALUES
  (313, 'and', 'message_from_client', NULL, NULL, NULL),
  (314, 'and', 'sla_before_next_fail', 'sla_working_time_less', '10м', NULL),
  (315, 'and', 'sla_after_last_fail', 'sla_calendar_more', '1ч', NULL),
  (316, 'and', 'sla_before_next_fail', 'sla_calendar_more', '10м', NULL);
INSERT INTO trigger_conditions (trigger_id, `boolean`, target, target_subtype, `condition`, value) VALUES
  (313, 'and', 'sla_policy', NULL, 'not_equals', '2'),
  (315, 'and', 'sla_policy', NULL, 'equals', '2');
INSERT INTO trigger_actions (trigger_id, action, value, post_body) VALUES
  (313, 'update_sla_policy', '2', NULL),
  (314, 'create_private_comment', 'Скоро нарушение SLA', NULL),
  (315, 'update_sla_policy', '{"sla_policy_id":1,"sla_slot_id":null}', NULL),
  (316, 'create_private_comment', 'Не сработает', NULL);

-- Компании клиентов: 22 — с адресом (PHP serialize, «США» — 6 байт), доменами и аватаром; 23 — пустой адрес;
-- 24 — чужой компании. Клиенты 1–3 — в компании 22 (счётчик в предпросмотре). Правило 317 ставит компанию 22.
INSERT INTO client_companies (id, name, note, domains, phone, address, vip, company_id, avatar) VALUES
  (22, 'Alpha Company', 'Ключевой партнёр', 'alpha.example, @mail.alpha.example', '+1 555 0100',
   'a:3:{s:7:"country";s:6:"США";s:4:"city";s:8:"New-York";s:7:"address";s:0:"";}', 1, 7, '/storage/companies/22.png'),
  (23, 'Beta Group', NULL, NULL, NULL, 'a:3:{s:7:"country";s:0:"";s:4:"city";s:0:"";s:7:"address";s:0:"";}', 0, 7, NULL),
  (24, 'Чужая компания', NULL, NULL, NULL, NULL, 0, 8, NULL);
INSERT INTO clients (id, name, company_id, client_company_id) VALUES
  (9001, 'Client A', 7, 22), (9002, 'Client B', 7, 22), (9003, 'Client C', 7, 22), (9004, 'Client D', 7, NULL);
INSERT INTO triggers (id, company_id, name, description, enabled, manual_starting, position, use_word_forms, ignore_html, is_time_based, deleted) VALUES
  (317, 7, 'Клиенты Alpha', NULL, 1, 0, 14, 0, 1, 0, 0);
INSERT INTO trigger_targets (trigger_id, `boolean`, target, `condition`, value, new_value) VALUES
  (317, 'and', 'message_from_client', NULL, NULL, NULL);
INSERT INTO trigger_actions (trigger_id, action, value, post_body) VALUES
  (317, 'update_company', '22', NULL);
