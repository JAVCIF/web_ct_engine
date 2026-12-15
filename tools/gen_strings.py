"""Genera src/WebCTEngine.App/Strings/es.xaml y en.xaml desde tools/strings.py (dict S = {clave: (es, en)}).
Uso: python tools/gen_strings.py   (desde la raíz del repo)"""
import io, os
from xml.sax.saxutils import escape
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ns = {}
exec(io.open(os.path.join(root, 'tools', 'strings.py'), encoding='utf-8').read(), ns)
S = ns['S']
for i, lang in enumerate(['es', 'en']):
    out = ['<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"',
           '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"',
           '                    xmlns:sys="clr-namespace:System;assembly=System.Runtime">']
    for k, v in S.items():
        if v[i].startswith('{'):
            raise SystemExit(f'{k}: un texto no puede empezar con "{{" (XAML lo toma como extensión)')
        out.append(f'    <sys:String x:Key="{k}" xml:space="preserve">{escape(v[i]).replace(chr(10), "&#10;")}</sys:String>')
    out.append('</ResourceDictionary>')
    io.open(os.path.join(root, 'src', 'WebCTEngine.App', 'Strings', f'{lang}.xaml'), 'w', encoding='utf-8').write('\n'.join(out) + '\n')
print(f'{len(S)} textos')
