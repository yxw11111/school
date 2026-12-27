import re
d=open('Campus.unity','r',encoding='utf-8',errors='replace').read()
key='\\\\u6811\\\\u5E72'
# 解析所有 GameObject 块 (fileID -> components)
blocks={}
for m in re.finditer(r'--- !u!(\d+) &(\d+)\n(\w+):\n(.*?)(?=\n--- !u!|\Z)', d, re.S):
    blocks[(int(m.group(2)))] = (int(m.group(1)), m.group(3), m.group(4))

trees=[]
for fid,(typ,cls,body) in blocks.items():
    if typ==1 and ('m_Name: "'+key+'"') in body:
        # 找 component 中的 Transform
        comps=re.findall(r'component: \{fileID: (\d+)\}', body)
        for cid in comps:
            cid=int(cid)
            if cid in blocks and blocks[cid][1]=='Transform':
                tbody=blocks[cid][2]
                pm=re.search(r'm_LocalPosition: \{x: ([-\d.eE+]+), y: ([-\d.eE+]+), z: ([-\d.eE+]+)\}', tbody)
                if pm:
                    wx,wy,wz=float(pm.group(1)),float(pm.group(2)),float(pm.group(3))
                    trees.append((-wx, wz, fid))  # 逻辑X = -世界X
                    break
print('树干总数:', len(trees))
# 1号 = 三期宿舍A 逻辑(96,-44), 占地 X∈[90,102], Z∈[-49.5,-38.5]
# 北边 = Z < -49.5, 且 X 接近 96
north=[t for t in trees if t[1] < -49.5 and 80 < t[0] < 112]
print('--- 1号北边(X 80~112, Z<-49.5)的树, 逻辑坐标 ---')
for lx,lz,fid in sorted(north, key=lambda t:(t[1])):
    print(f'  逻辑({lx:.2f},{lz:.2f}) 世界({-lx:.2f},{lz:.2f}) fid={fid}')
print('--- 全部树按Z排序(北->南) X>80 ---')
for lx,lz,fid in sorted([t for t in trees if t[0]>80], key=lambda t:t[1]):
    print(f'  逻辑({lx:.1f},{lz:.1f})')
