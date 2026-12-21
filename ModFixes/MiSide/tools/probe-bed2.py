import sys; sys.path.insert(0,'.')
from mslib import *
S=Scene(r"F:\Granny\Granny_Data\level3")
for rid in (7635,):
    go,r,tree,mats=S.info(rid); print(go.m_Name,mats,tree["m_StaticBatchInfo"])
    try:
        m=S.mesh(rid); print(S.bounds(m), [len(x) for x in m["subs"]], m["world"])
    except Exception as ex: print("ERR",ex)
import re
pat=re.compile("sovrum|bedroom|sang|bunk|sleep|matt|madrass|seng|bed",re.I)
for p,o in S.objs.items():
    if o.type.name=="GameObject":
        n=o.read().m_Name
        if pat.search(n): print(p,n, end=" | ")
