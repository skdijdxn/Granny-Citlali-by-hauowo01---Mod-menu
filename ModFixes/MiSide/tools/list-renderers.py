import sys; sys.path.insert(0,'.')
from mslib import *
import re
path,pat=sys.argv[1],re.compile(sys.argv[2],re.I)
S=Scene(path)
for rid,o in S.renderers():
    go,r,tree,mats=S.info(rid)
    if pat.search(go.m_Name) or any(pat.search(m) for m in mats):
        try:
            m=S.mesh(rid); 
            if m is None: continue
            lo,hi=S.bounds(m)
            print(rid,go.m_Name,mats,"world" if m["world"] else "local","min",np.round(lo,2),"max",np.round(hi,2),"tris",sum(len(x) for x in m["subs"]))
        except Exception as ex: print(rid,go.m_Name,"ERR",ex)
