from pathlib import Path
import subprocess as sp,zipfile,shutil
root=Path(__file__).resolve().parent
def run(*args):sp.run(['dotnet',*args],cwd=root,check=True)
run('run','--project','Development/PrintTests/Test.csproj','-p:NuGetAudit=false')
out=root/'out'
out.mkdir(exist_ok=True)
with zipfile.ZipFile(out/'payload.zip','w',zipfile.ZIP_DEFLATED) as z:
 for y in ['2022','2024']:
  dest=out/y
  if dest.exists():shutil.rmtree(dest)
  run('build','Data/MaxToolsPrint.csproj','-c','Release','-p:EnableWindowsTargeting=true','-p:RevitYear='+y,'-p:CopyLocalLockFileAssemblies=true','-p:NuGetAudit=false','-o',str(dest))
  for f in dest.glob('*.dll'):
   if not f.name.startswith('RevitAPI'):z.write(f,y+'/'+f.name)
  z.write(root/'NOTICES.txt',y+'/NOTICES.txt')
run('build','Setup/Setup.csproj','-c','Release','-p:NuGetAudit=false','-o',str(out/'installer'))
with zipfile.ZipFile(out/'MaxToolsPrint_0.9.355_EXE.zip','w',zipfile.ZIP_DEFLATED) as z:
 exe=out/'installer/MaxToolsPrint_0.9.355_Setup.exe'
 z.write(exe,exe.name)
