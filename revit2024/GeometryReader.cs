using System;
using System.Linq;
using Autodesk.Revit.DB;
using System.Collections.Generic;
namespace BimBatch2024;
internal static partial class NativeQueries {
    internal static GeometryRecord Geometry(Document d,long id){
        var e=d.GetElement(new ElementId(id));
        if(e==null)return new GeometryRecord{id=id,exists=false};
        var family=e as FamilyInstance;var type=d.GetElement(e.GetTypeId()) as ElementType;
        var box=e.get_BoundingBox(null);
        var curve=e is Grid g?g.Curve:(e.Location as LocationCurve)?.Curve;
        var line=CurveData(curve);
        var pt=e.Location is LocationPoint p?Point(p.Point):null;
        object location=pt;
        if(curve!=null&&curve.IsBound)location=new{start=Point(curve.GetEndPoint(0)),end=Point(curve.GetEndPoint(1))};
        var row=new GeometryRecord{id=id,exists=true,name=e.Name,category=e.Category?.Name,
            family=family?.Symbol?.Family?.Name??type?.FamilyName,type=type?.Name,typeId=type?.Id.Value,hostId=family?.Host?.Id.Value,
            levelId=e.LevelId==ElementId.InvalidElementId?null:e.LevelId.Value,
            boxMm=box==null?null:new{min=Point(box.Transform.OfPoint(box.Min)),max=Point(box.Transform.OfPoint(box.Max))},
            curveMm=line,pointMm=pt,locationMm=location,areaM2=Double(e,BuiltInParameter.HOST_AREA_COMPUTED)*.09290304,
            volumeM3=Double(e,BuiltInParameter.HOST_VOLUME_COMPUTED)*.028316846592};
        if(e is Wall wall){
            row.baseLevelId=wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.AsElementId().Value;
            row.topLevelId=wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId().Value;
            row.baseOffsetMm=Double(e,BuiltInParameter.WALL_BASE_OFFSET)*304.8;
            row.topOffsetMm=Double(e,BuiltInParameter.WALL_TOP_OFFSET)*304.8;
            row.heightMm=Double(e,BuiltInParameter.WALL_USER_HEIGHT_PARAM)*304.8;
            row.flipped=wall.Flipped;row.thicknessMm=wall.Width*304.8;
            row.locationLine=wall.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM)?.AsInteger();
        }
        if(e is Floor floor){
            row.thicknessMm=Thickness(floor.FloorType);
            row.baseOffsetMm=Double(e,BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)*304.8;
            if(d.GetElement(floor.SketchId) is Sketch sketch){
                var rings=new List<object>();
                foreach(CurveArray ring in sketch.Profile)rings.Add(ring.Cast<Curve>().Select(CurveData).ToArray());
                row.profileMm=rings.ToArray();
            }
        }
        return row;
    }
    static double? Thickness(FloorType ft)=>ft.GetCompoundStructure()?.GetWidth()*304.8;
    internal static object Many(Document doc,long[] ids){
        if(ids==null||ids.Length<1||ids.Length>100||ids.Any(i=>i<=0))throw new ArgumentException("elementIds 需要 1–100 个正整数。");
        return new {items=ids.Select(i=>Geometry(doc,i)).ToArray(),truncated=false};
    }
}