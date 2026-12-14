using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitAi.Engine.Abstractions.Services;

namespace RevitAi.Engine.Revit.Services;

internal static class Stair2024
{
    internal static StairResult Build(Document doc, Level bottom, Level top, int runCount, double widthMm,
        double depthMm, double wellMm, double landingMm, double xMm, double yMm,
        string? turn = null, string? heading = null, double baseOffsetMm = 0)
    {
        if (runCount < 1 || runCount > 3 || widthMm < 500 || depthMm < 150 || depthMm > 450 ||
            wellMm < 0 || landingMm < widthMm || top.ProjectElevation <= bottom.ProjectElevation + baseOffsetMm / 304.8)
            throw new ArgumentException("楼梯需 1–3 跑、正标高差、有效梯宽和踏步深度，平台进深至少等于梯宽。");
        double Ft(double mm) => mm / 304.8;
        var width = Ft(widthMm);
        var tread = Ft(depthMm);
        var pitch = Ft(widthMm + wellMm);
        var land = Ft(landingMm);
        var originX = Ft(xMm);
        var originY = Ft(yMm);
        var baseZ = bottom.ProjectElevation + Ft(baseOffsetMm);
        var first = heading switch { "X-" => -XYZ.BasisX, "Y+" => XYZ.BasisY, "Y-" => -XYZ.BasisY, _ => XYZ.BasisX };
        var across = XYZ.BasisZ.CrossProduct(first) * (turn == "Right" ? -1 : 1);
        XYZ ModelPoint(double u, double v, double z) => new XYZ(originX, originY, z) + first * u + across * v;
        var x = 0d;
        var y = 0d;
        var direction = 1;
        ElementId stairsId;
        var runs = new List<ElementId>();
        using var group = new TransactionGroup(doc, "创建多跑楼梯");
        if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("楼梯事务组不能开始。");
        try
        {
            using var scope = new StairsEditScope(doc, "创建多跑楼梯");
            stairsId = scope.Start(bottom.Id, top.Id);
            try
            {
                using (var transaction = new Transaction(doc, "绘制梯段和平台"))
                {
                    transaction.Start();
                    var stair = (Stairs)doc.GetElement(stairsId);
                    if (Math.Abs(baseOffsetMm) > 1e-6)
                    {
                        var offset = stair.get_Parameter(BuiltInParameter.STAIRS_BASE_OFFSET);
                        if (offset == null || !offset.Set(Ft(baseOffsetMm)))
                            throw new InvalidOperationException("楼梯类型不支持设定底标高偏移。");
                    }
                    stair.ActualTreadDepth = tread;
                    doc.Regenerate();
                    var desired = stair.DesiredRisersNumber;
                    var completed = 0;
                    if (desired < runCount * 2) throw new InvalidOperationException("标高差不足以按要求拆分梯段。");
                    for (var i = 0; i < runCount; i++)
                    {
                        var risers = desired / runCount + (i < desired % runCount ? 1 : 0);
                        var startZ = baseZ + completed * stair.ActualRiserHeight;
                        var start = ModelPoint(x, y, startZ);
                        StairsRun? match = null;
                        double endX = x;
                        foreach (var allowance in new[] { 0, -1, 1 })
                        {
                            using var candidate = new SubTransaction(doc);
                            candidate.Start();
                            endX = x + direction * tread * (risers + allowance);
                            var run = StairsRun.CreateStraightRun(doc, stairsId,
                                Line.CreateBound(start, ModelPoint(endX, y, startZ)), StairsRunJustification.Center);
                            run.ActualRunWidth = width;
                            if (run.ActualRisersNumber == risers)
                            {
                                if (candidate.Commit() != TransactionStatus.Committed)
                                    throw new InvalidOperationException("梯段没有提交。");
                                match = run;
                                break;
                            }
                            candidate.RollBack();
                        }
                        if (match == null) throw new InvalidOperationException($"无法按设计布置第 {i + 1} 个梯段的 {risers} 个踢面。");
                        runs.Add(match.Id);
                        completed += risers;
                        if (i + 1 < runCount)
                        {
                            var far = endX + direction * land;
                            var low = y - width / 2;
                            var high = y + pitch + width / 2;
                            var z = completed * stair.ActualRiserHeight;
                            var points = new[] { ModelPoint(endX, low, 0), ModelPoint(far, low, 0),
                                ModelPoint(far, high, 0), ModelPoint(endX, high, 0) };
                            var loop = new CurveLoop();
                            for (var v = 0; v < 4; v++) loop.Append(Line.CreateBound(points[v], points[(v + 1) % 4]));
                            StairsLanding.CreateSketchedLanding(doc, stairsId, loop, z);
                        }
                        x = endX;
                        y += pitch;
                        direction *= -1;
                    }
                    doc.Regenerate();
                    if (stair.ActualRisersNumber != desired || stair.GetStairsRuns().Count != runCount ||
                        stair.GetStairsLandings().Count != runCount - 1)
                        throw new InvalidOperationException("楼梯实际踢面、梯段或平台数量不符。");
                    if (transaction.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("梯段写入失败。");
                }
                scope.Commit(new RejectErrors());
            }
            catch { if (scope.IsActive) scope.Cancel(); throw; }
            if (!(doc.GetElement(stairsId) is Stairs result) || result.GetStairsRuns().Count != runCount ||
                result.GetStairsLandings().Count != runCount - 1)
                throw new InvalidOperationException("楼梯提交后未读回全部构件。");
            if (group.Assimilate() != TransactionStatus.Committed) throw new InvalidOperationException("楼梯事务组未提交。");
            return new StairResult(checked((int)stairsId.Value), checked((int)runs[0].Value), runCount,
                (top.ProjectElevation - baseZ) * 304.8, "Revit 2024 多跑折返梯与定尺寸平台");
        }
        catch
        {
            if (group.GetStatus() == TransactionStatus.Started) group.RollBack();
            throw;
        }
    }

    private sealed class RejectErrors : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            var messages = accessor.GetFailureMessages();
            if (messages.Any(message => message.GetSeverity() != FailureSeverity.Warning))
                return FailureProcessingResult.ProceedWithRollBack;
            foreach (var message in messages) accessor.DeleteWarning(message);
            return FailureProcessingResult.Continue;
        }
    }
}
