namespace BimBatch2024;
internal sealed class GeometryRecord {
    public long id;
    public bool exists;
    public string name,category,family,type;
    public long? typeId,hostId,levelId,baseLevelId,topLevelId;
    public object boxMm,curveMm,pointMm,locationMm,profileMm;
    public double? areaM2,volumeM3,baseOffsetMm,topOffsetMm,heightMm,thicknessMm;
    public bool? flipped;
    public int? locationLine;
    public static object Capabilities()=>new{unit="mm",maxIds=100,fields=System.Array.ConvertAll(typeof(GeometryRecord).GetFields(),f=>f.Name),batch="query_model.get_element_geometry",profiles="profileMm"};
}