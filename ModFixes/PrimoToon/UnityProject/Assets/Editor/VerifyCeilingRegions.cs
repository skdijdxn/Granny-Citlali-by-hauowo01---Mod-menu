using System;using System.IO;using System.Collections.Generic;using UnityEngine;
public static class VerifyCeilingRegions {
    private static bool IsUpstairsBedroomRegion(Vector3 center)
    {
        return center.y >= 19.8f && center.y < 27.2f && (center.x < -7.36f || center.z < -1.67f) && center.z >= -12.90f;
    }
    private static bool IsKitchenRegion(Vector3 center)
    {
        return center.x > 6.22f && center.y >= 13.1f && center.y < 20.3f && center.z >= -1.67f && center.z < 14.5f;
    }
    private static bool IsBathroomRegion(Vector3 center)
    {
        return center.x > 6.22f && center.y >= 19.8f && center.y < 27.2f && center.z >= -1.67f;
    }
    private struct FloorPoly
    {
        internal List<Vector3> Pts;
        internal List<Vector3> Nrms;
    }

    private static FloorPoly ClipPolyByAxisPlane(FloorPoly poly, int axis, float plane, bool keepGreater)
    {
        var outPts = new List<Vector3>(poly.Pts.Count + 1);
        var outNrms = new List<Vector3>(poly.Pts.Count + 1);
        int count = poly.Pts.Count;
        for (int i = 0; i < count; i++)
        {
            Vector3 p1 = poly.Pts[i], n1 = poly.Nrms[i];
            Vector3 p2 = poly.Pts[(i + 1) % count], n2 = poly.Nrms[(i + 1) % count];
            float d1 = (axis == 0 ? p1.x : p1.z) - plane;
            float d2 = (axis == 0 ? p2.x : p2.z) - plane;
            bool in1 = keepGreater ? d1 >= 0f : d1 <= 0f;
            bool in2 = keepGreater ? d2 >= 0f : d2 <= 0f;
            if (in1) { outPts.Add(p1); outNrms.Add(n1); }
            if (in1 != in2 && ((d1 < 0f && d2 > 0f) || (d1 > 0f && d2 < 0f)))
            {
                float t = d1 / (d1 - d2);
                outPts.Add(Vector3.Lerp(p1, p2, t));
                outNrms.Add(Vector3.Lerp(n1, n2, t).normalized);
            }
        }
        return new FloorPoly { Pts = outPts, Nrms = outNrms };
    }

    private static void SplitFloorPolys(List<FloorPoly> polys, int axis, float plane)
    {
        for (int idx = polys.Count - 1; idx >= 0; idx--)
        {
            var poly = polys[idx];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int k = 0; k < poly.Pts.Count; k++)
            {
                float c = axis == 0 ? poly.Pts[k].x : poly.Pts[k].z;
                if (c < lo) lo = c;
                if (c > hi) hi = c;
            }
            if (lo >= plane || hi <= plane) continue;
            polys.RemoveAt(idx);
            var loPoly = ClipPolyByAxisPlane(poly, axis, plane, false);
            var hiPoly = ClipPolyByAxisPlane(poly, axis, plane, true);
            if (loPoly.Pts.Count >= 3) polys.Add(loPoly);
            if (hiPoly.Pts.Count >= 3) polys.Add(hiPoly);
        }
    }


    private static void EmitCeilingTriangles(
        Vector3 va, Vector3 vb, Vector3 vc,
        Vector3 na, Vector3 nb, Vector3 nc,
        List<Vector3> outV, List<Vector3> outN, List<Vector2> outU, List<int>[] groups)
    {
        var polys = new List<FloorPoly>(4) {
            new FloorPoly { Pts = new List<Vector3>(3) { va, vb, vc }, Nrms = new List<Vector3>(3) { na, nb, nc } }
        };
        // Static-batch triangles can span several rooms. Material selection by
        // their original center produces diagonal patches of another ceiling.
        // Clip at every boundary used by the room predicates before choosing.
        SplitFloorPolys(polys, 0, -7.36f);
        SplitFloorPolys(polys, 0, 6.22f);
        SplitFloorPolys(polys, 2, -12.90f);
        SplitFloorPolys(polys, 2, -1.67f);
        SplitFloorPolys(polys, 2, 14.5f);
        for (int p = 0; p < polys.Count; p++)
        {
            var pts = polys[p].Pts;
            var nrms = polys[p].Nrms;
            Vector3 center = Vector3.zero;
            for (int k = 0; k < pts.Count; k++) center += pts[k];
            center /= pts.Count;
            int group;
            float uvScale;
            if (IsUpstairsBedroomRegion(center)) { group = 6; uvScale = 3.5f; }
            else if (IsKitchenRegion(center)) { group = 7; uvScale = 3.5f; }
            else if (IsBathroomRegion(center)) { group = 8; uvScale = 2.5f; }
            else { group = 9; uvScale = 4f; }
            for (int k = 1; k + 1 < pts.Count; k++)
            {
                if (Vector3.Cross(pts[k] - pts[0], pts[k + 1] - pts[0]).sqrMagnitude < 1e-10f) continue;
                int[] tri = { 0, k, k + 1 };
                for (int t = 0; t < 3; t++)
                {
                    int index = tri[t];
                    Vector3 position = pts[index];
                    groups[group].Add(outV.Count);
                    outV.Add(position); outN.Add(nrms[index]);
                    outU.Add(new Vector2(position.x, position.z) / uvScale);
                }
            }
        }
    }
public static void Run() {
 var lines=new List<string>{"file,sourceTri,group,ax,ay,az,bx,by,bz,cx,cy,cz"};
 foreach(var file in Directory.GetFiles("F:/Granny/ModFixes/MiSide/build","granny-*-surfaces.bin")) {
  using(var r=new BinaryReader(File.OpenRead(file))) {
   r.ReadBytes(8);int vc=r.ReadInt32(),ic=r.ReadInt32();
   var v=new Vector3[vc];var n=new Vector3[vc];var u=new Vector2[vc];var t=new int[ic];
   for(int i=0;i<vc;i++)v[i]=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
   for(int i=0;i<vc;i++)n[i]=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
   for(int i=0;i<vc;i++)u[i]=new Vector2(r.ReadSingle(),r.ReadSingle());
   for(int i=0;i<ic;i++)t[i]=r.ReadInt32();
   for(int i=0;i<ic;i+=3) {
    var a=v[t[i]];var b=v[t[i+1]];var c=v[t[i+2]];
    if(Vector3.Cross(b-a,c-a).normalized.y>=-.7f)continue;
    float uMin=Mathf.Min(u[t[i]].x,Mathf.Min(u[t[i+1]].x,u[t[i+2]].x));
    float uMax=Mathf.Max(u[t[i]].x,Mathf.Max(u[t[i+1]].x,u[t[i+2]].x));
    float vMin=Mathf.Min(u[t[i]].y,Mathf.Min(u[t[i+1]].y,u[t[i+2]].y));
    float vMax=Mathf.Max(u[t[i]].y,Mathf.Max(u[t[i+1]].y,u[t[i+2]].y));
    if(uMin>=.745f&&uMax<=1.005f&&vMin>=.285f&&vMax<=.360f)continue;
    var ov=new List<Vector3>();var on=new List<Vector3>();var ou=new List<Vector2>();var g=new List<int>[13];
    for(int k=0;k<g.Length;k++)g[k]=new List<int>();
    EmitCeilingTriangles(a,b,c,n[t[i]],n[t[i+1]],n[t[i+2]],ov,on,ou,g);
    for(int k=6;k<=9;k++) for(int j=0;j<g[k].Count;j+=3) {
     var values=new List<string>{Path.GetFileName(file),(i/3).ToString(),k.ToString()};
     for(int z=0;z<3;z++){var p=ov[g[k][j+z]];values.Add(p.x.ToString("R",System.Globalization.CultureInfo.InvariantCulture));values.Add(p.y.ToString("R",System.Globalization.CultureInfo.InvariantCulture));values.Add(p.z.ToString("R",System.Globalization.CultureInfo.InvariantCulture));}
     lines.Add(string.Join(",",values));
    }
   }
  }
 }
 File.WriteAllLines("F:/Temp/ceiling-split-native-csharp.csv",lines);
 Debug.Log("Ceiling split triangles "+(lines.Count-1));
}
}
