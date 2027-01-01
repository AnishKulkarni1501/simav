import os, matplotlib
matplotlib.use('Agg'); import matplotlib.pyplot as plt, numpy as np
OUT=os.path.join(os.environ['TEMP'],'rpt','charts')
plt.rcParams.update({'font.family':'serif','font.serif':['Times New Roman','DejaVu Serif'],'font.size':11,'axes.spines.top':False,'axes.spines.right':False})
C1,C2,C3,C4='#2f5d8a','#8fb3d9','#c8553d','#e6b35a'
drivers=['Autopilot','LLM\nplanner*','Policy','Policy +\nrecovery','System','System +\nrecovery']
reach={'seen':[62.7,35.0,56.7,71.7,59.0,64.0],'heldout':[55.0,30.0,60.5,79.5,56.5,54.5]}
clean={'seen':[59.3,35.0,48.7,54.7,56.0,61.0],'heldout':[55.0,30.0,48.0,44.0,56.5,54.5]}
coll={'seen':[0.95,0.46,2.72,3.15,1.07,0.77],'heldout':[0.20,0.00,2.35,2.71,0.14,0.11]}
stuck={'seen':[23.3,30.0,34.3,17.7,25.0,16.0],'heldout':[22.0,27.5,35.0,6.0,23.0,13.0]}
slow={'seen':[13.7,35.0,9.0,10.7,16.0,20.0],'heldout':[23.0,42.5,4.5,14.5,20.5,32.5]}
x=np.arange(6); w=0.38
fig,axs=plt.subplots(1,2,figsize=(7.2,3.3),sharey=True)
for ax,st,t in zip(axs,('seen','heldout'),('Seen streets (300 episodes)','Held-out street (200 episodes)')):
    b1=ax.bar(x-w/2,reach[st],w,color=C1,label='Reached'); b2=ax.bar(x+w/2,clean[st],w,color=C2,label='Reached, no collision')
    for b in list(b1)+list(b2): ax.text(b.get_x()+b.get_width()/2,b.get_height()+1,'%.1f'%b.get_height(),ha='center',va='bottom',rotation=90,fontsize=7)
    ax.set_xticks(x); ax.set_xticklabels(drivers,fontsize=7.5); ax.set_title(t,fontsize=11); ax.set_ylim(0,100)
axs[0].set_ylabel('% of episodes'); axs[0].legend(fontsize=9,frameon=False,loc='upper left')
fig.text(0.01,0.005,'* LLM planner on the first 40 seeds of each set',fontsize=8); fig.tight_layout(rect=(0,0.03,1,1)); fig.savefig(OUT+'/bench_reach.png',dpi=220)
fig,ax=plt.subplots(figsize=(7.4,3.2))
b1=ax.bar(x-w/2,coll['seen'],w,color=C3,label='Seen'); b2=ax.bar(x+w/2,coll['heldout'],w,color=C4,label='Held-out')
for b in list(b1)+list(b2): ax.text(b.get_x()+b.get_width()/2,b.get_height()+0.04,'%.2f'%b.get_height(),ha='center',fontsize=8)
ax.set_xticks(x); ax.set_xticklabels(drivers,fontsize=8); ax.set_ylabel('Collisions per km'); ax.legend(frameon=False,fontsize=9)
fig.tight_layout(); fig.savefig(OUT+'/bench_coll.png',dpi=220)
fig,axs=plt.subplots(1,2,figsize=(7.2,3.2),sharey=True)
for ax,st,t in zip(axs,('seen','heldout'),('Seen streets','Held-out street')):
    r=np.array(reach[st]); s=np.array(stuck[st]); l=np.array(slow[st])
    ax.bar(x,r,0.6,color=C1,label='Reached'); ax.bar(x,s,0.6,bottom=r,color=C3,label='Out of time, stuck'); ax.bar(x,l,0.6,bottom=r+s,color=C4,label='Out of time, too slow')
    ax.set_xticks(x); ax.set_xticklabels(drivers,fontsize=7.5); ax.set_title(t,fontsize=11); ax.set_ylim(0,100)
axs[0].set_ylabel('% of episodes'); axs[1].legend(fontsize=8.5,frameon=False,loc='lower right',bbox_to_anchor=(1,1.08),ncol=3)
fig.tight_layout(); fig.savefig(OUT+'/bench_ends.png',dpi=220)
cls=['Car','Dog','Motor-\ncycle','Auto-\nrickshaw','Bus','Cow','Person']; rec=[92.8,96.3,79.5,74.1,72.0,46.4,37.3]; n=[893,27,83,255,82,28,836]
fig,axs=plt.subplots(1,2,figsize=(7.2,3.0),gridspec_kw={'width_ratios':[2.2,1]})
b=axs[0].bar(cls,rec,color=C1)
for bb,v,k in zip(b,rec,n): axs[0].text(bb.get_x()+bb.get_width()/2,v+1.5,'%.0f%%\n(n=%d)'%(v,k),ha='center',fontsize=7.5)
axs[0].set_ylim(0,115); axs[0].set_ylabel('Recall (%)'); axs[0].set_title('Recall by class',fontsize=11); axs[0].tick_params(axis='x',labelsize=8.5)
d=['0–20 m','20–40 m','40+ m']; dv=[78.4,58.8,38.0]
b=axs[1].bar(d,dv,color=C2)
for bb,v in zip(b,dv): axs[1].text(bb.get_x()+bb.get_width()/2,v+1.5,'%.0f%%'%v,ha='center',fontsize=8)
axs[1].set_ylim(0,115); axs[1].set_title('Recall by distance',fontsize=11); axs[1].tick_params(axis='x',labelsize=8.5)
fig.tight_layout(); fig.savefig(OUT+'/det_recall.png',dpi=220)
thr=['0.25','0.35','Server','0.50']; P=[78.9,86.1,83.9,91.2]; R=[69.2,65.8,67.8,55.3]
fig,ax=plt.subplots(figsize=(4.6,3.0)); ax.plot(R,P,'o-',color=C1)
for r,p,t in zip(R,P,thr): ax.annotate(t,(r,p),textcoords='offset points',xytext=(6,-10),fontsize=9)
ax.set_xlabel('Recall (%)'); ax.set_ylabel('Precision (%)'); ax.set_xlim(50,75); ax.set_ylim(75,95); ax.grid(alpha=0.3)
fig.tight_layout(); fig.savefig(OUT+'/det_pr.png',dpi=220)
print('ok')
