"""Validate a single 8-seat lab run from its saved events and cgroup samples."""
import csv
import datetime as dt
from math import ceil
from pathlib import Path
from statistics import mean
import sys

folder = Path(sys.argv[1]) if len(sys.argv)>1 else Path(__file__).resolve().parents[1]/"output"/"lab"
events = (folder/"events.log").read_text(encoding="ascii").splitlines()
stamp = lambda t: dt.datetime.fromisoformat(t[:26].replace("Z","+00:00")).replace(tzinfo=dt.timezone.utc)
rows = []
for line in events:
    if " [LAB] " not in line:
        continue
    time, msg = line.split(" [LAB] ", 1)
    name, *values = msg.split()
    fields = dict(pair.split("=", 1) for pair in values if "=" in pair)
    rows.append((stamp(time), name, fields))

def find(name, **match):
    return [(t, fields) for t, kind, fields in rows if kind==name and
            all(fields.get(k)==str(v) for k,v in match.items())]

def check(value, msg):
    if not value:
        sys.exit("INCOMPLETE: "+msg)

def single(name, **match):
    results=find(name, **match)
    check(len(results)==1, name+" "+str(match))
    return results[0]

check(not find("halted"), "test harness error")
check(sum("NetworkManagerSystem.AddPlayerInternal(" in line for line in events)==8,"8 server player events")
check([int(x["unique"]) for t,x in find("JOIN")]==list(range(1,9)),"8 unique users")
vote = single("BALLOT", votes=8, connecting=0, ready=8)[0]
stages = find("VERIFIED", participants=8, distinctBodies=8, ready=8, ack=8, transports=8)
check(len(stages)==2 and stages[0][1]["map"]!=stages[1][1]["map"],"two distinct stages with 8 live players")
first,second = [t for t,_ in stages]
start=next((t for t,x in find("MOVE",radiusCount=8,seated=0) if float(x["chargeRate"])>0),None)
check(start, "8 players inside charge radius")
end, result = single("EXIT",charged="1.00",alive=8)
finished, summary=single("PASS",join=8,votes=8,cleared=1,alive=8)
check(vote<first<start<end<second<finished, "event ordering")
check(int(result["maxBosses"])>=1 and int(summary["minPackets"])>0, "boss event and traffic")
check(any(start<=t<end and int(r["bosses"])>0 for t,r in find("SAMPLE")), "live boss")
check(any(first<=t<second and r["tp"]=="Finished-1.00" and r["bosses"]=="0"
          for t,r in find("SAMPLE")), "teleporter completion and boss defeat")
check(all(r["users"]==r["ready"]==r["ack"]==r["living"]==r["part"]==r["bodies"]=="8"
          for t,r in find("SAMPLE") if start<=t<end or second<t<=finished), "8 active seats")
check((finished-second).total_seconds()>=15, "second stage observation")
print("PASS:", [x["map"] for _,x in stages], result, summary)
print(f"Transfer to eight loaded bodies: {(second-end).total_seconds():.2f} s")
with (folder/"metrics.csv").open(encoding="ascii") as file:
    data=[(dt.datetime.fromisoformat(r["utc"]),r) for r in csv.DictReader(file)]

def phase(title,a,b):
    segment=[r for t,r in data if a<=t<=b]
    check(segment, title+" samples")
    print(title, str(a)[11:19],str(b)[11:19],len(segment),"samples")
    for k in ("cores","busy_thread_pct","working_mib","host_available_mib","cpu_steal_pct","throttled_ms","oom_kills"):
        values=sorted(float(r[k]) for r in segment)
        print(f" {k:20} min={values[0]:.3f} mean={mean(values):.3f} p95={values[ceil(0.95*len(values))-1]:.3f} max={values[-1]:.3f}")

phase("combat",start,end)
phase("transfer",end,second)
phase("second stage",second,finished)
phase("overall",vote,finished)
samples=[x for t,x in find("SAMPLE") if start<=t<=end]
for k in ("clock","tx","mobs","bosses"):
    v=[float(x[k]) for x in samples]
    print(f"combat {k}: min={min(v):.3f} mean={mean(v):.3f} max={max(v):.3f}")
