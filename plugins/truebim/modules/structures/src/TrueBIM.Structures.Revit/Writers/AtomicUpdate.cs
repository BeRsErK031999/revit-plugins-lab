using System;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace TrueBIM.Structures.Revit
{
    // One Undo item. A committed inner transaction lets us read Revit's final
    // geometry before sealing the ownership records in the same group.
    internal sealed class AtomicUpdate : IFailuresPreprocessor, ITransactionFinalizer
    {
        private readonly string caption, buildTitle, stampTitle;

        internal AtomicUpdate() : this("TrueBIM · КР — армирование","Разместить стержни","Проверить и отметить стержни") { }
        internal AtomicUpdate(string groupTitle, string buildTitle, string stampTitle)
        {
            caption = groupTitle; this.buildTitle = buildTitle; this.stampTitle = stampTitle;
        }
        private static AtomicUpdate pending;
        private TransactionGroup group;
        private Transaction step;
        private readonly Stopwatch commits = new Stopwatch();
        internal double CommitMilliseconds { get { return commits.Elapsed.TotalMilliseconds; } }

        internal static bool IsPending { get { return pending != null; } }

        internal void Run(Document doc, Action build, Action stamp, Action verify)
        {
            ExecuteGroup(doc, build, stamp, verify, false);
        }

        internal void Preview(Document doc, Action build, Action stamp, Action verify)
        {
            ExecuteGroup(doc, build, stamp, verify, true);
        }

        private void ExecuteGroup(Document doc, Action build, Action stamp, Action verify, bool preview)
        {
            if (IsPending) throw new InvalidOperationException("Revit завершает предыдущую операцию.");
            group = new TransactionGroup(doc, caption);
            try
            {
                if (group.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать группу транзакций.");
                Execute(doc, buildTitle, build);
                Execute(doc, stampTitle, stamp);
                verify();
                // CloseGroup in finally must confirm rollback before returning the preview.
                if (preview) return;
                commits.Start();
                var result = group.Assimilate();
                commits.Stop();
                if (result != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил группу транзакций.");
            }
            finally
            {
                if (pending != this) CloseGroup();
            }
        }

        private void Execute(Document doc, string title, Action action)
        {
            step = new Transaction(doc, title);
            try
            {
                if (step.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать операцию «" + title + "».");
                using (FailureHandlingOptions options = step.GetFailureHandlingOptions())
                {
                    options.SetForcedModalHandling(true);
                    options.SetFailuresPreprocessor(this);
                    options.SetTransactionFinalizer(this);
                    step.SetFailureHandlingOptions(options);
                }
                // Exceptions including RegenerationFailedException propagate through
                // the rollback path. No document reads are allowed on that path.
                action();
                commits.Start();
                TransactionStatus result = step.Commit();
                commits.Stop();
                CheckPending(result);
                if (result != TransactionStatus.Committed || step.GetStatus() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил операцию «" + title +
                        "». Проверьте формы, ограничения и права на элементы.");
            }
            finally
            {
                if (pending != this)
                {
                    try
                    {
                        TransactionStatus status = step.GetStatus();
                        CheckPending(status);
                        if (status == TransactionStatus.Started)
                        {
                            TransactionStatus result = step.RollBack();
                            CheckPending(result);
                            if (result != TransactionStatus.RolledBack)
                                throw new InvalidOperationException("Откат операции не подтверждён Revit.");
                        }
                    }
                    finally
                    {
                        if (pending != this) step.Dispose();
                    }
                }
            }
        }

        private void CloseGroup()
        {
            try
            {
                if (group.GetStatus() == TransactionStatus.Started &&
                    group.RollBack() != TransactionStatus.RolledBack)
                    throw new InvalidOperationException("Revit не подтвердил откат группы. Проверьте модель.");
            }
            finally { group.Dispose(); }
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            FailureSeverity severity = accessor.GetSeverity();
            return severity == FailureSeverity.Warning || severity == FailureSeverity.None
                ? FailureProcessingResult.Continue
                : FailureProcessingResult.ProceedWithRollBack;
        }

        private void CheckPending(TransactionStatus status)
        {
            if (status != TransactionStatus.Pending) return;
            // Forced modal handling normally rules this out. If a custom failure
            // processor defers completion, only the Revit finalizer can close the group.
            pending = this;
            throw new InvalidOperationException("Revit завершает обработку ошибок. " +
                "После завершения группа будет отменена. Затем повторно выберите конструкцию.");
        }

        private void FinishPending()
        {
            if (pending != this) return;
            try
            {
                CloseGroup();
                pending = null;
            }
            catch (Exception ex)
            {
                // A failed deferred rollback must block further writes in this session.
                System.Diagnostics.Trace.TraceError("TrueBIM · КР: deferred rollback failed ({0})", ex.GetType().Name);
            }
            finally { step.Dispose(); }
        }

        public void OnCommitted(Document doc, string name) { FinishPending(); }
        public void OnRolledBack(Document doc, string name) { FinishPending(); }
    }
}
