using System.Collections.Immutable;

using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Tools;
using CrystalCode.Storage.Sessions;
using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Engine.Home;

/// <summary>Maps the Engine's session interchange model to relational rows.</summary>
internal static class SessionStorageMapper
{
    public static StoredSession Write(SessionDocument document, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (strict)
        {
            ValidateDocument(document);
        }

        var usage = document.Usage;
        var cumulative = document.CumulativeUsage;
        var samples = document.CacheUsageSamples ?? ImmutableList<SessionCacheUsageSample>.Empty;
        return new StoredSession
        {
            Header = new SessionEntity
            {
                Id = document.Id!,
                Workspace = document.Workspace,
                PlanMode = document.PlanMode,
                Mode = document.Mode,
                AttachmentMarkersTagged = document.AttachmentMarkersTagged,
                CreatedUtc = document.CreatedUtc,
                UpdatedUtc = document.UpdatedUtc,
                UserTurns = document.UserTurns,
                ModelCalls = document.ModelCalls,
                ToolCalls = document.ToolCalls,
                ItemCount = document.Items.Count,
                FirstUserText = FirstUserText(document),
                Topic = document.Topic,
                Source = document.Source,
                Category = document.Category,
                TopicSource = document.TopicSource,
                UsageInputTokens = usage?.InputTokenCount,
                UsageOutputTokens = usage?.OutputTokenCount,
                UsageReasoningTokens = usage?.ReasoningTokenCount,
                CumulativeInputTokens = cumulative?.InputTokenCount,
                CumulativeOutputTokens = cumulative?.OutputTokenCount,
                CumulativeReasoningTokens = cumulative?.ReasoningTokenCount
            },
            Access = document.Access.Select(static rule => rule is null
                ? new AccessRuleEntity { Path = string.Empty, Mode = string.Empty }
                : new AccessRuleEntity
                {
                    Path = rule.Path,
                    Mode = rule.Mode,
                    SourcePath = rule.SourcePath
                }).ToArray(),
            DisabledTools = WriteDisabled(document.DisabledBuiltInTools),
            Items = WriteItems(document.Items),
            Archive = WriteItems(document.Archive ?? document.Items),
            Attachments = document.Attachments.Select(WriteAttachment).ToArray(),
            Todos = document.Todos.Select(WriteTodo).ToArray(),
            CacheTotals = WriteCache(document.CacheUsage),
            CacheWrites = WriteCacheWrites(document.CacheUsage?.WritesByLifetime),
            CacheSamples = samples.Select(WriteSample).ToArray(),
            Children = document.Children.Select(WriteChild).ToArray(),
            Activities = document.Activities,
            Metrics = document.Metrics is { } metrics ? new SessionMetricsEntity
            {
                FirstTokenTicks = metrics.FirstTokenTicks,
                RequestTicks = metrics.RequestTicks,
                OutputTokens = metrics.OutputTokens,
                TimedOutputTokens = metrics.TimedOutputTokens,
                TimedRequestTicks = metrics.TimedRequestTicks,
                Retries = metrics.Retries,
                Compactions = metrics.Compactions,
                LastCompactionUtc = metrics.LastCompactionUtc,
                LastCompactionTicks = metrics.LastCompactionTicks,
                Succeeded = metrics.Succeeded,
                Failed = metrics.Failed,
                Rejected = metrics.Rejected
            } : null,
            ReasoningTotals = document.ReasoningStats is { } reasoning
                ? new ReasoningTotalsEntity { ReportedTokens = reasoning.ReportedTokens }
                : null,
            Pursuit = WritePursuit(document.Pursue)
        };
    }

    private static void ValidateDocument(SessionDocument document)
    {
        if (document.Access is null || document.Access.Any(static rule => rule is null)
            || document.Todos.Any(static todo => todo is null)
            || document.CacheUsageSamples?.Any(static sample => sample is null) == true)
        {
            throw new InvalidDataException("Session metadata is invalid.");
        }

        ValidateItems(document.Items);
        ValidateItems(document.Archive ?? document.Items);
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in document.Children)
        {
            if (string.IsNullOrWhiteSpace(child.Id) || !children.Add(child.Id) || child.Model is null
                || child.Tools is null || child.Notes is null
                || child.Todos is null || child.Todos.Any(static todo => todo is null))
            {
                throw new InvalidDataException("Child session metadata is invalid.");
            }

            ValidateItems(child.Items);
            ValidateItems(child.Archive);
        }
    }

    private static void ValidateItems(IReadOnlyList<SessionItemDocument>? items)
    {
        if (items is null || items.Any(static item => item is null
            || item.Content?.Any(static part => part is null) == true
            || item.Segments?.Any(static segment => segment is null) == true))
        {
            throw new InvalidDataException("Session transcript contains an invalid item.");
        }
    }

    public static SessionDocument Read(StoredSession session, bool strictAttachments = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        var header = session.Header;
        return new SessionDocument
        {
            Id = header.Id,
            Workspace = header.Workspace,
            PlanMode = header.PlanMode,
            Mode = header.Mode,
            AttachmentMarkersTagged = header.AttachmentMarkersTagged,
            CreatedUtc = header.CreatedUtc,
            UpdatedUtc = header.UpdatedUtc,
            UserTurns = header.UserTurns,
            ModelCalls = header.ModelCalls,
            ToolCalls = header.ToolCalls,
            Topic = header.Topic,
            Source = header.Source,
            Category = header.Category,
            TopicSource = header.TopicSource,
            Access = session.Access.Select(static row => new DirectoryAccess(row.Path, row.Mode, row.SourcePath)).ToArray(),
            DisabledBuiltInTools = ReadDisabled(session.DisabledTools),
            Items = ReadItems(session.Items),
            Archive = ReadItems(session.Archive),
            Attachments = ReadAttachments(session.Attachments, strictAttachments).ToList(),
            Todos = session.Todos.Select(ReadTodo).ToList(),
            Usage = ReadUsage(header.UsageInputTokens, header.UsageOutputTokens, header.UsageReasoningTokens),
            CumulativeUsage = ReadUsage(
                header.CumulativeInputTokens,
                header.CumulativeOutputTokens,
                header.CumulativeReasoningTokens),
            Activities = session.Activities.ToImmutableList(),
            Metrics = session.Metrics is { } metrics ? new SessionMetrics
            {
                FirstTokenTicks = metrics.FirstTokenTicks,
                RequestTicks = metrics.RequestTicks,
                OutputTokens = metrics.OutputTokens,
                TimedOutputTokens = metrics.TimedOutputTokens,
                TimedRequestTicks = metrics.TimedRequestTicks,
                Retries = metrics.Retries,
                Compactions = metrics.Compactions,
                LastCompactionUtc = metrics.LastCompactionUtc,
                LastCompactionTicks = metrics.LastCompactionTicks,
                Succeeded = metrics.Succeeded,
                Failed = metrics.Failed,
                Rejected = metrics.Rejected
            } : null,
            ReasoningStats = ReadReasoningStats(session.ReasoningTotals),
            CacheUsage = ReadCache(session.CacheTotals, session.CacheWrites),
            CacheUsageSamples = session.CacheSamples.Select(ReadSample).ToImmutableList(),
            Children = session.Children.Select(child => ReadChild(child, strictAttachments)).ToList(),
            Pursue = ReadPursuit(session.Pursuit)
        };
    }

    internal static SessionReasoningStats? ReadReasoningStats(ReasoningTotalsEntity? reasoning) =>
        reasoning is null ? null : new SessionReasoningStats(reasoning.ReportedTokens);

    private static StoredChild WriteChild(ChildSessionDocument child)
    {
        var model = child.Model;
        var compaction = model.Compaction;
        return new StoredChild
        {
            Header = new ChildSessionEntity
            {
                ChildId = child.Id,
                ParentCallId = child.ParentCallId,
                Agent = child.Agent,
                Label = child.Label,
                Status = child.Status,
                StopReason = child.StopReason,
                SystemPrompt = child.SystemPrompt,
                PromptClock = child.PromptClock,
                ModelProvider = model.Provider,
                ModelName = model.Model,
                ModelThinking = model.Thinking,
                ModelContext = model.Context,
                ModelTier = model.Tier,
                ModelSpeed = model.Speed,
                HasCompactionModel = compaction is not null,
                CompactionProvider = compaction?.Provider,
                CompactionName = compaction?.Model,
                CompactionThinking = compaction?.Thinking,
                CompactionContext = compaction?.Context,
                CompactionTier = compaction?.Tier,
                CompactionSpeed = compaction?.Speed,
                ModelCalls = child.ModelCalls,
                ToolCalls = child.ToolCalls,
                UsageInputTokens = child.Usage?.InputTokenCount,
                UsageOutputTokens = child.Usage?.OutputTokenCount,
                UsageReasoningTokens = child.Usage?.ReasoningTokenCount,
                CumulativeInputTokens = child.CumulativeUsage?.InputTokenCount,
                CumulativeOutputTokens = child.CumulativeUsage?.OutputTokenCount,
                CumulativeReasoningTokens = child.CumulativeUsage?.ReasoningTokenCount
            },
            Tools = child.Tools.Select(static name => new ChildToolEntity { Name = name }).ToArray(),
            Notes = child.Notes.Select(static text => new ChildNoteEntity { Text = text }).ToArray(),
            Items = WriteItems(child.Items),
            Archive = WriteItems(child.Archive),
            Todos = child.Todos.Select(WriteTodo).ToArray(),
            Attachments = child.Attachments.Select(WriteAttachment).ToArray()
        };
    }

    private static ChildSessionDocument ReadChild(StoredChild child, bool strictAttachments)
    {
        var header = child.Header;
        var model = new AgentModelSettings
        {
            Provider = header.ModelProvider,
            Model = header.ModelName,
            Thinking = header.ModelThinking,
            Context = header.ModelContext,
            Tier = header.ModelTier,
            Speed = header.ModelSpeed,
            Compaction = header.HasCompactionModel
                ? new AgentModelSettings
                {
                    Provider = header.CompactionProvider,
                    Model = header.CompactionName,
                    Thinking = header.CompactionThinking,
                    Context = header.CompactionContext,
                    Tier = header.CompactionTier,
                    Speed = header.CompactionSpeed
                }
                : null
        };
        return new ChildSessionDocument
        {
            Id = header.ChildId,
            ParentCallId = header.ParentCallId,
            Agent = header.Agent,
            Label = header.Label,
            Status = header.Status,
            StopReason = header.StopReason,
            SystemPrompt = header.SystemPrompt,
            PromptClock = header.PromptClock,
            Tools = child.Tools.OrderBy(static row => row.Position).Select(static row => row.Name).ToArray(),
            Model = model,
            Items = ReadItems(child.Items).ToArray(),
            Archive = ReadItems(child.Archive).ToArray(),
            Todos = child.Todos.Select(ReadTodo).ToArray(),
            Attachments = ReadAttachments(child.Attachments, strictAttachments).ToArray(),
            Usage = ReadUsage(header.UsageInputTokens, header.UsageOutputTokens, header.UsageReasoningTokens),
            CumulativeUsage = ReadUsage(header.CumulativeInputTokens, header.CumulativeOutputTokens, header.CumulativeReasoningTokens),
            ModelCalls = header.ModelCalls,
            ToolCalls = header.ToolCalls,
            Notes = child.Notes.OrderBy(static row => row.Position).Select(static row => row.Text).ToArray()
        };
    }

    private static StoredPursuit? WritePursuit(PursueDocument? pursuit)
    {
        if (pursuit is null)
        {
            return null;
        }

        return new StoredPursuit
        {
            Header = new PursuitEntity
            {
                PursueId = pursuit.Id,
                RunId = pursuit.RunId,
                Objective = pursuit.Objective,
                Status = pursuit.Status,
                ReasonCode = pursuit.ReasonCode,
                Reason = pursuit.Reason,
                Checks = pursuit.Checks,
                Continuations = pursuit.Continuations,
                Stalls = pursuit.Stalls,
                NextStep = pursuit.NextStep
            },
            Checks = pursuit.History.Select(check => new PursueCheckEntity
            {
                CheckId = check.Id,
                ObjectiveId = check.ObjectiveId,
                RunId = check.RunId,
                CheckIndex = check.Index,
                CheckedUtc = check.CheckedUtc,
                Verdict = check.Verdict,
                Reason = check.Reason,
                NextStep = check.NextStep,
                UsageInputTokens = check.Usage?.InputTokenCount,
                UsageOutputTokens = check.Usage?.OutputTokenCount,
                UsageReasoningTokens = check.Usage?.ReasoningTokenCount,
                Evidence = check.Evidence.Select(static evidence => new PursueEvidenceEntity
                {
                    Number = evidence.Number, Kind = evidence.Kind, Text = evidence.Text
                }).ToList(),
                Waits = check.WaitFor.Select(static wait => new PursueWaitEntity { Text = wait }).ToList()
            }).ToArray()
        };
    }

    private static PursueDocument? ReadPursuit(StoredPursuit? stored)
    {
        if (stored is null)
        {
            return null;
        }

        var header = stored.Header;
        return new PursueDocument
        {
            Id = header.PursueId,
            RunId = header.RunId,
            Objective = header.Objective,
            Status = header.Status,
            ReasonCode = header.ReasonCode,
            Reason = header.Reason,
            Checks = header.Checks,
            Continuations = header.Continuations,
            Stalls = header.Stalls,
            NextStep = header.NextStep,
            History = stored.Checks.OrderBy(static check => check.Position).Select(check => new PursueCheckRecord(
                check.CheckId,
                check.ObjectiveId,
                check.RunId,
                check.CheckIndex,
                check.CheckedUtc,
                check.Verdict,
                check.Reason,
                check.NextStep,
                check.Evidence.OrderBy(static evidence => evidence.Position)
                    .Select(static evidence => new PursueEvidence(evidence.Number, evidence.Kind, evidence.Text)).ToArray(),
                check.Waits.OrderBy(static wait => wait.Position).Select(static wait => wait.Text).ToArray(),
                ReadTokenUsage(check.UsageInputTokens, check.UsageOutputTokens, check.UsageReasoningTokens))).ToArray()
        };
    }

    private static TokenUsage? ReadTokenUsage(long? input, long? output, long? reasoning) =>
        input is null || output is null ? null : new TokenUsage(input.Value, output.Value, reasoning);

    private static List<TranscriptItemEntity> WriteItems(IEnumerable<SessionItemDocument> items) =>
    [
        .. items.Select(item => new TranscriptItemEntity
        {
            Kind = item.Kind ?? string.Empty,
            Role = item.Role,
            Text = item.Text,
            CallId = item.CallId,
            Name = item.Name,
            Arguments = item.Arguments,
            InputKind = item.InputKind,
            Status = item.Status,
            StateFormat = item.StateFormat,
            StateData = DecodeState(item.StateData),
            Content = item.Content?.Select(part => new TranscriptContentPartEntity
            {
                Text = part.Text,
                AttachmentKind = part.AttachmentKind is { } kind ? ResourceKinds.Word(kind) : null,
                AttachmentNumber = part.AttachmentNumber
            }).ToList() ?? [],
            Segments = item.Segments?.Select(segment => new ReasoningSegmentEntity
            {
                Text = segment.Text,
                Kind = segment.Kind
            }).ToList() ?? []
        })
    ];

    private static List<SessionItemDocument> ReadItems(IEnumerable<TranscriptItemEntity> items) =>
    [
        .. items.Select(item => new SessionItemDocument
        {
            Kind = item.Kind,
            Role = item.Role,
            Text = item.Text,
            CallId = item.CallId,
            Name = item.Name,
            Arguments = item.Arguments,
            InputKind = item.InputKind,
            Status = item.Status,
            StateFormat = item.StateFormat,
            StateData = item.StateData is null ? null : Convert.ToBase64String(item.StateData),
            Content = item.Content.Count == 0 ? null : item.Content.Select(part => new SessionContentPartDocument
            {
                Text = part.Text,
                AttachmentKind = ResourceKinds.TryParse(part.AttachmentKind, out var kind) ? kind : null,
                AttachmentNumber = part.AttachmentNumber
            }).ToList(),
            Segments = item.Segments.Select(segment => new SessionReasoningSegment
            {
                Text = segment.Text,
                Kind = segment.Kind
            }).ToList()
        })
    ];

    private static byte[]? DecodeState(string? data)
    {
        if (data is null)
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(data);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException("Session reasoning state is not valid base64 data.", exception);
        }
    }

    private static IReadOnlyList<DisabledToolEntity> WriteDisabled(BuiltInToolDisablementDocument? disabled)
    {
        var rows = new List<DisabledToolEntity>();
        rows.AddRange((disabled?.Plan ?? []).Select((name, position) => new DisabledToolEntity
        {
            Scope = "plan", Position = position, Name = name
        }));
        rows.AddRange((disabled?.Work ?? []).Select((name, position) => new DisabledToolEntity
        {
            Scope = "work", Position = position, Name = name
        }));
        return rows;
    }

    private static BuiltInToolDisablementDocument? ReadDisabled(IReadOnlyList<DisabledToolEntity> rows)
    {
        var plan = rows.Where(static row => row.Scope == "plan").OrderBy(static row => row.Position)
            .Select(static row => row.Name).ToList();
        var work = rows.Where(static row => row.Scope == "work").OrderBy(static row => row.Position)
            .Select(static row => row.Name).ToList();
        return plan.Count == 0 && work.Count == 0 ? null : new BuiltInToolDisablementDocument { Plan = plan, Work = work };
    }

    private static AttachmentEntity WriteAttachment(SessionAttachmentDocument attachment) => new()
    {
        Kind = ResourceKinds.Word(attachment.Kind),
        Number = attachment.Number,
        MimeType = attachment.MimeType ?? string.Empty,
        ContentHash = attachment.ContentHash,
        FileName = attachment.FileName,
        Uri = attachment.Uri
    };

    private static IEnumerable<SessionAttachmentDocument> ReadAttachments(
        IEnumerable<AttachmentEntity> attachments, bool strict)
    {
        foreach (var attachment in attachments)
        {
            if (!ResourceKinds.TryParse(attachment.Kind, out var kind))
            {
                if (strict)
                {
                    throw new InvalidDataException($"Attachment {attachment.Number} has an unsupported kind.");
                }

                continue;
            }

            yield return new SessionAttachmentDocument
            {
                Kind = kind,
                Number = attachment.Number,
                MimeType = attachment.MimeType,
                ContentHash = attachment.ContentHash,
                FileName = attachment.FileName,
                Uri = attachment.Uri
            };
        }
    }

    private static TodoEntity WriteTodo(SessionTodoDocument todo) => new()
    {
        TodoId = todo.Id ?? string.Empty,
        Content = todo.Content ?? string.Empty,
        Status = todo.Status ?? string.Empty
    };

    private static SessionTodoDocument ReadTodo(TodoEntity todo) => new()
    {
        Id = todo.TodoId,
        Content = todo.Content,
        Status = todo.Status
    };

    private static CacheTotalsEntity? WriteCache(SessionCacheUsage? cache) => cache is null ? null : new CacheTotalsEntity
    {
        RequestCount = cache.RequestCount,
        InputTokens = cache.InputTokens,
        ReadTokens = cache.ReadTokens,
        WriteTokens = cache.WriteTokens,
        MissTokens = cache.MissTokens,
        ReadReports = cache.ReadReports,
        WriteReports = cache.WriteReports,
        InputReports = cache.InputReports,
        MissReports = cache.MissReports,
        ComparableRequests = cache.ComparableRequests,
        ComparableInputTokens = cache.ComparableInputTokens,
        ComparableReadTokens = cache.ComparableReadTokens
    };

    private static IReadOnlyList<CacheWriteEntity> WriteCacheWrites(IReadOnlyList<ProviderCacheWriteUsage>? writes) =>
        (writes ?? []).Select(static write => new CacheWriteEntity
        {
            LifetimeSeconds = write.LifetimeSeconds, Tokens = write.Tokens, Reports = write.Reports
        }).ToArray();

    private static SessionCacheUsage? ReadCache(CacheTotalsEntity? totals, IReadOnlyList<CacheWriteEntity> writes) =>
        totals is null ? null : new SessionCacheUsage
        {
            RequestCount = totals.RequestCount,
            InputTokens = totals.InputTokens,
            ReadTokens = totals.ReadTokens,
            WriteTokens = totals.WriteTokens,
            MissTokens = totals.MissTokens,
            ReadReports = totals.ReadReports,
            WriteReports = totals.WriteReports,
            InputReports = totals.InputReports,
            MissReports = totals.MissReports,
            ComparableRequests = totals.ComparableRequests,
            ComparableInputTokens = totals.ComparableInputTokens,
            ComparableReadTokens = totals.ComparableReadTokens,
            WritesByLifetime = writes.OrderBy(static row => row.Position)
                .Select(static row => new ProviderCacheWriteUsage(row.LifetimeSeconds, row.Tokens, row.Reports)).ToArray()
        };

    private static CacheSampleEntity WriteSample(SessionCacheUsageSample sample) => new()
    {
        StartedUtc = sample.StartedUtc,
        InputTokens = sample.InputTokens,
        ReadTokens = sample.ReadTokens,
        WriteTokens = sample.WriteTokens,
        UncachedInputTokens = sample.UncachedInputTokens,
        Scope = sample.Scope,
        Provider = sample.Provider,
        Model = sample.Model,
        Writes = (sample.WritesByLifetime ?? []).Select(static write => new CacheSampleWriteEntity
        {
            LifetimeSeconds = write.LifetimeSeconds, Tokens = write.Tokens, Reports = write.Reports
        }).ToList()
    };

    private static SessionCacheUsageSample ReadSample(CacheSampleEntity sample) => new(
        sample.StartedUtc,
        sample.InputTokens,
        sample.ReadTokens,
        sample.WriteTokens,
        sample.Writes.OrderBy(static row => row.Position)
            .Select(static row => new ProviderCacheWriteUsage(row.LifetimeSeconds, row.Tokens, row.Reports)).ToArray(),
        sample.UncachedInputTokens,
        sample.Scope,
        sample.Provider,
        sample.Model);

    private static SessionUsageDocument? ReadUsage(long? input, long? output, long? reasoning) =>
        input is null && output is null && reasoning is null
            ? null
            : new SessionUsageDocument
            {
                InputTokenCount = input ?? 0,
                OutputTokenCount = output ?? 0,
                ReasoningTokenCount = reasoning
            };

    private static string FirstUserText(SessionDocument document)
    {
        var first = FirstUserMessage(document.Archive) ?? FirstUserMessage(document.Items);
        return string.IsNullOrWhiteSpace(first)
            ? "compacted conversation"
            : string.Join(' ', first.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? FirstUserMessage(IEnumerable<SessionItemDocument>? items) =>
        items?.FirstOrDefault(static item =>
            string.Equals(item.Kind, "message", StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase))?.BodyText;
}
