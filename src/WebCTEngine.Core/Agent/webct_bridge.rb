# Web CT Engine - puente para RPG Maker XP / VX / VX Ace (RGSS1 / RGSS2 / RGSS3).
# Lo instala Web CT Engine: Game.ini apunta "Scripts=" a WebCT_Scripts.dat, que trae este
# puente y luego carga los scripts originales del juego (sirve aunque el juego este cifrado).
# "Restaurar original" deja Game.ini como estaba. Habla con Web CT por 127.0.0.1 con la
# misma API que el agente de JavaScript. Codigo compatible con Ruby 1.8.1 (XP/VX) y 1.9 (VX Ace):
# solo ASCII aqui; los textos con acentos pasan por WebCT.t().

unless $__wct
  $__wct = {
    'locks' => {}, 'scan' => nil, 'log' => [], 'seq' => 0, 'watch' => false, 'snaps' => {},
    'lang' => 'es', 'poll' => nil, 'extra' => {}, 'frame' => 0, 'net' => nil, 'hooked' => false,
    'ctx' => nil, 'ce' => {}, 'cemap' => nil, 'bypass' => false
  }
end
$__wct['iid'] ||= sprintf('%x%x', (Time.now.to_f * 1000).to_i, rand(0x7fffffff))   # identifica este proceso del juego
$__wct['port'] = __WCT_PORT__
$__wct['key'] = '__WCT_KEY__'
$__wct['orig'] = '__WCT_SCRIPTS__'
$__wct['title'] = '__WCT_TITLE__'
$__wct['dir'] = '__WCT_DIR__'
$__wct['hooked'] = false      # se reinstalan tras cargar los scripts (F12 en XP/VX los vuelve a evaluar)
$__wct['cemap'] = nil

module WebCT
  MAX_DEPTH = 6 unless const_defined?(:MAX_DEPTH)
  MAX_LEAVES = 400000 unless const_defined?(:MAX_LEAVES)
  EPS = 0.000001 unless const_defined?(:EPS)
  S = $__wct unless const_defined?(:S)

  # -------------------------------------------------------------- utilidades

  def self.t(s)
    s.gsub(/\\u([0-9a-fA-F]{4})/) { [$1.hex].pack('U') }
  end

  def self.u8(s)
    s.force_encoding('UTF-8') if s.respond_to?(:force_encoding)
    s
  end

  def self.L(es, en)
    t(S['lang'] == 'es' ? es : en)
  end

  def self.rgss
    return 3 if defined?(rgss_main) || Kernel.respond_to?(:rgss_main, true)
    return 2 if defined?(RPG::BaseItem)
    1
  end

  def self.now_ms
    (Time.now.to_f * 1000).to_i
  end

  # -------------------------------------------------------------- JSON

  def self.jstr(s)
    s = s.to_s
    begin
      return '"' + s + '"' if s =~ /\A[ !#-\[\]-~]*\z/
    rescue Exception
    end
    out = '"'
    cps = begin
      s.unpack('U*')
    rescue Exception
      s.unpack('C*')
    end
    cps.each do |c|
      if c == 34 then out << '\\"'
      elsif c == 92 then out << '\\\\'
      elsif c < 32 || c == 127 then out << sprintf('\\u%04x', c)
      elsif c < 127 then out << c.chr
      elsif c < 0x10000 then out << sprintf('\\u%04x', c)
      else
        c -= 0x10000
        out << sprintf('\\u%04x\\u%04x', 0xD800 + (c >> 10), 0xDC00 + (c & 0x3FF))
      end
    end
    out << '"'
  end

  def self.j(v)
    case v
    when nil then 'null'
    when true then 'true'
    when false then 'false'
    when Integer then v.to_s
    when Float then (v.nan? || v.infinite?) ? 'null' : v.to_s
    when String then jstr(v)
    when Symbol then jstr(v.to_s)
    when Array then '[' + v.map { |x| j(x) }.join(',') + ']'
    when Hash
      parts = []
      v.each { |k, x| parts << (jstr(k.to_s) + ':' + j(x)) }
      '{' + parts.join(',') + '}'
    else jstr(v.to_s)
    end
  end

  class JParser
    def initialize(s)
      @s = s
      @i = 0
    end

    def ch
      @s[@i, 1]
    end

    def ws
      @i += 1 while @i < @s.size && " \t\r\n".include?(ch)
    end

    def parse
      ws
      v = value
      ws
      v
    end

    def value
      ws
      c = ch
      if c == '{' then obj
      elsif c == '[' then arr
      elsif c == '"' then str
      elsif @s[@i, 4] == 'true' then @i += 4; true
      elsif @s[@i, 5] == 'false' then @i += 5; false
      elsif @s[@i, 4] == 'null' then @i += 4; nil
      else num
      end
    end

    def obj
      h = {}
      @i += 1
      ws
      if ch == '}' then @i += 1; return h end
      loop do
        ws
        k = str
        ws
        raise 'json' unless ch == ':'
        @i += 1
        h[k] = value
        ws
        c = ch
        @i += 1
        break if c == '}'
        raise 'json' unless c == ','
      end
      h
    end

    def arr
      a = []
      @i += 1
      ws
      if ch == ']' then @i += 1; return a end
      loop do
        a << value
        ws
        c = ch
        @i += 1
        break if c == ']'
        raise 'json' unless c == ','
      end
      a
    end

    def str
      raise 'json' unless ch == '"'
      @i += 1
      out = WebCT.u8('')
      loop do
        raise 'json' if @i >= @s.size
        c = ch
        @i += 1
        break if c == '"'
        if c == '\\'
          e = ch
          @i += 1
          case e
          when 'n' then out << "\n"
          when 't' then out << "\t"
          when 'r' then out << "\r"
          when 'b' then out << "\b"
          when 'f' then out << "\f"
          when 'u'
            cp = @s[@i, 4].hex
            @i += 4
            if cp >= 0xD800 && cp < 0xDC00 && @s[@i, 2] == '\\u'
              lo = @s[@i + 2, 4].hex
              @i += 6
              cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00)
            end
            out << [cp].pack('U')
          else out << e
          end
        else
          out << c
        end
      end
      WebCT.u8(out)
    end

    def num
      st = @i
      @i += 1 while @i < @s.size && '+-0123456789.eE'.include?(ch)
      t = @s[st, @i - st]
      raise 'json' if t.empty?
      (t.include?('.') || t.include?('e') || t.include?('E')) ? t.to_f : t.to_i
    end
  end

  def self.parse_json(s)
    JParser.new(s).parse
  end

  # -------------------------------------------------------------- rutas
  # ["$game_party", "@gold"], ["$game_variables", 25], ["$game_actors", 1, "@hp"]
  # Claves de Hash: enteros tal cual, simbolos como ":nombre", textos tal cual.

  def self.pkey(path)
    j(path)
  end

  def self.root_obj(name)
    raise 'root' unless name.is_a?(String) && name =~ /\A\$[A-Za-z_][A-Za-z0-9_]*\z/
    eval(name)
  end

  def self.indexed?(o)
    (defined?(Game_Variables) && o.is_a?(Game_Variables)) ||
      (defined?(Game_Switches) && o.is_a?(Game_Switches)) ||
      (defined?(Game_Actors) && o.is_a?(Game_Actors))
  end

  def self.hkey(k)
    return k.to_s[1..-1].to_sym if k.is_a?(String) && k[0, 1] == ':'
    k
  end

  def self.step(cur, k)
    raise 'nil' if cur.nil?
    if cur.is_a?(Hash) then cur[hkey(k)]
    elsif cur.is_a?(Array) then raise 'idx' unless k.is_a?(Integer); cur[k]
    elsif k.is_a?(Integer) && indexed?(cur) then cur[k]
    elsif k.is_a?(String) && k[0, 1] == '@' then cur.instance_variable_get(k)
    else raise 'step'
    end
  end

  def self.resolve(path)
    cur = root_obj(path[0])
    i = 1
    while i < path.size
      cur = step(cur, path[i])
      i += 1
    end
    cur
  end

  def self.assign(path, value)
    raise 'path' if path.size < 2
    parent = resolve(path[0..-2])
    k = path[-1]
    if parent.is_a?(Hash) then parent[hkey(k)] = value
    elsif parent.is_a?(Array) then parent[k] = value
    elsif k.is_a?(Integer) && indexed?(parent) && !(defined?(Game_Actors) && parent.is_a?(Game_Actors))
      bypass { parent[k] = value }
      $game_map.need_refresh = true if $game_map && $game_map.respond_to?(:need_refresh=)
    elsif k.is_a?(String) && k[0, 1] == '@' then parent.instance_variable_set(k, value)
    else raise 'assign'
    end
  end

  def self.bypass
    old = S['bypass']
    S['bypass'] = true
    begin
      yield
    ensure
      S['bypass'] = old
    end
  end

  def self.fmt_path(path)
    out = path[0].to_s
    path[1..-1].each do |k|
      out += k.is_a?(Integer) ? "[#{k}]" : ".#{k}"
    end
    out
  end

  def self.db_name(db, id)
    return '' unless db.is_a?(Array) && id.is_a?(Integer)
    o = db[id]
    o && o.respond_to?(:name) ? o.name.to_s : ''
  rescue Exception
    ''
  end

  def self.sys_names(kind)
    return [] unless defined?($data_system) && $data_system
    a = kind == 'sw' ? $data_system.switches : $data_system.variables
    a.is_a?(Array) ? a : []
  rescue Exception
    []
  end

  def self.actor_name(id)
    a = $game_actors && $game_actors[id]
    a ? a.name.to_s : id.to_s
  rescue Exception
    id.to_s
  end

  def self.label(path)
    r = path[0]
    n = path.size
    if r == '$game_variables' && n == 2
      return L('Variable ', 'Variable ') + path[1].to_s + label_suffix(sys_names('var')[path[1]])
    elsif r == '$game_switches' && n == 2
      return L('Interruptor ', 'Switch ') + path[1].to_s + label_suffix(sys_names('sw')[path[1]])
    elsif r == '$game_party'
      return L('Oro', 'Gold') if path[1] == '@gold' && n == 2
      return L('Pasos', 'Steps') if path[1] == '@steps' && n == 2
      if n == 3 && path[2].is_a?(Integer)
        return L('Objeto ', 'Item ') + path[2].to_s + ': ' + db_name($data_items, path[2]) if path[1] == '@items'
        return L('Arma ', 'Weapon ') + path[2].to_s + ': ' + db_name($data_weapons, path[2]) if path[1] == '@weapons'
        return L('Armadura ', 'Armor ') + path[2].to_s + ': ' + db_name($data_armors, path[2]) if path[1] == '@armors'
      end
    elsif r == '$game_actors' && n >= 3 && path[1].is_a?(Integer)
      return actor_name(path[1]) + t(' \u00b7 ') + path[2..-1].map { |k| k.to_s.sub(/\A@/, '') }.join('.')
    elsif r == '$game_troop' && n >= 4 && path[1] == '@enemies' && path[2].is_a?(Integer)
      e = ($game_troop.instance_variable_get('@enemies') || [])[path[2]] rescue nil
      nm = (e && e.respond_to?(:name)) ? e.name.to_s : path[2].to_s
      return L('Enemigo ', 'Enemy ') + (path[2] + 1).to_s + ' (' + nm + ')' + t(' \u00b7 ') +
             path[3..-1].map { |k| k.to_s.sub(/\A@/, '') }.join('.')
    end
    fmt_path(path)
  end

  def self.label_suffix(name)
    name.nil? || name.to_s.empty? ? '' : t(' \u00b7 ') + name.to_s
  end

  def self.short(v)
    if v.is_a?(String)
      cps = (v.unpack('U*') rescue nil)
      return cps[0, 79].pack('U*') + t('\u2026') if cps && cps.size > 80
    end
    v
  end

  def self.leaf?(v)
    v.nil? || v == true || v == false || v.is_a?(Integer) || v.is_a?(Float) || v.is_a?(String)
  end

  SKIP_CLASS = /\A(Sprite|Spriteset|Window|Scene|Bitmap|Viewport|Plane|Tilemap|Font|Color|Tone|Rect|Table|Win32API|IO|File|Proc|Method|UnboundMethod|Thread|Fiber|Module|Class|Struct|Regexp|Range|Symbol|Time|Mutex|Binding|RPG::|Zlib|WebCT|Audio|Graphics|Input|Cache)/ unless const_defined?(:SKIP_CLASS)

  def self.user_object?(v)
    return true if v.is_a?(Array) || v.is_a?(Hash)
    return false if leaf?(v) || v.is_a?(Module)
    !(v.class.name.to_s =~ SKIP_CLASS)
  end

  def self.children(obj)
    out = []
    if obj.is_a?(Hash)
      obj.each do |k, v|
        if k.is_a?(Integer) then out << [k, v] if k >= 0
        elsif k.is_a?(Symbol) then out << [':' + k.to_s, v]
        elsif k.is_a?(String) && k.size > 0 && k.size <= 200 && k[0, 1] != ':' then out << [k, v]
        end
      end
    elsif obj.is_a?(Array)
      obj.each_with_index { |v, i| out << [i, v] }
    elsif indexed?(obj)
      data = obj.instance_variable_get('@data')
      data.each_with_index { |v, i| out << [i, v] if i > 0 } if data.is_a?(Array)
    else
      obj.instance_variables.each do |iv|
        name = iv.to_s
        next if name[0, 6] == '@__wct'
        out << [name, obj.instance_variable_get(name)]
      end
    end
    out
  end

  STD_ROOTS = %w($game_variables $game_switches $game_self_switches $game_party $game_actors $game_system
                 $game_troop $game_player $game_timer $game_map) unless const_defined?(:STD_ROOTS)
  SKIP_GLOBALS = %w($game_temp $game_screen $game_message $scene $__wct $RGSS_SCRIPTS
                    $DEBUG $VERBOSE $PROGRAM_NAME $FILENAME $LOAD_PATH $LOADED_FEATURES
                    $stdin $stdout $stderr $defout $deferr) unless const_defined?(:SKIP_GLOBALS)

  def self.roots(include_map = true)
    out = []
    STD_ROOTS.each do |g|
      next if g == '$game_map' && !include_map
      v = (eval(g) rescue nil)
      out << [g] unless v.nil?
    end
    global_variables.each do |g|
      g = g.to_s
      next unless g =~ /\A\$[A-Za-z_][A-Za-z0-9_]*\z/
      next if STD_ROOTS.include?(g) || SKIP_GLOBALS.include?(g) || g =~ /\A\$data_/
      v = (eval(g) rescue nil)
      out << [g] if !v.nil? && !leaf?(v) && user_object?(v)
    end
    out
  end

  # Recorrido reanudable (Ruby 1.8 no tiene Fiber): run(deadline) procesa objetos hasta el plazo
  # y puede seguir en otra llamada. Asi el escaner trabaja por partes y el juego no se congela.
  class Walker
    attr_reader :count, :truncated

    def initialize(roots, max_depth, limit, &on_leaf)
      @seen = {}
      @count = 0
      @truncated = false
      @max_depth = max_depth
      @limit = limit
      @on_leaf = on_leaf
      @stack = []
      roots.each do |r|
        v = (WebCT.resolve(r) rescue nil)
        next if v.nil?
        @stack << [v, r, 0] if WebCT.user_object?(v) || WebCT.indexed?(v)
      end
    end

    # true = terminado
    def run(deadline)
      n = 0
      until @stack.empty?
        n += 1
        return false if n % 32 == 0 && deadline && WebCT.now_ms > deadline
        obj, path, depth = @stack.pop
        next if @seen[obj.object_id]
        @seen[obj.object_id] = true
        items = (WebCT.children(obj) rescue [])
        items.each do |k, v|
          next if v.nil?
          p = path + [k]
          if WebCT.leaf?(v)
            @on_leaf.call(p, v)
            @count += 1
            if @count >= @limit
              @truncated = true
              @stack = []
              break
            end
          elsif depth + 1 < @max_depth && (WebCT.user_object?(v) || WebCT.indexed?(v))
            @stack << [v, p, depth + 1]
          end
        end
      end
      true
    end
  end

  def self.walk(roots, max_depth = MAX_DEPTH, limit = MAX_LEAVES, &blk)
    w = Walker.new(roots, max_depth, limit, &blk)
    w.run(nil)
    { 'count' => w.count, 'truncated' => w.truncated }
  end

  # -------------------------------------------------------------- escaner

  def self.num?(v)
    v.is_a?(Integer) || v.is_a?(Float)
  end

  def self.type_ok(t, v)
    return num?(v) if t == 'number'
    return v.is_a?(String) if t == 'string'
    return (v == true || v == false) if t == 'bool'
    false
  end

  def self.eq(t, v, x, opt)
    if t == 'number'
      return false unless num?(x)
      return v.round == x.round || v.to_i == x if opt['rounded']
      return (v - x).abs <= EPS
    end
    if t == 'string'
      return v == x.to_s if opt['caseSensitive']
      return v.to_s.downcase == x.to_s.downcase
    end
    v == x
  end

  def self.match(mode, t, v, o, x, y, opt)
    return false unless type_ok(t, v)
    begin
      case mode
      when 'unknown' then true
      when 'exact' then eq(t, v, x, opt)
      when 'notequal' then !eq(t, v, x, opt)
      when 'contains' then v.to_s.downcase.include?(x.to_s.downcase)
      when 'greater' then v > x
      when 'less' then v < x
      when 'between' then v >= [x, y].min && v <= [x, y].max
      when 'changed' then t == 'number' ? (v - o).abs > EPS : v != o
      when 'unchanged' then t == 'number' ? (v - o).abs <= EPS : v == o
      when 'increased' then v > o
      when 'decreased' then v < o
      when 'incby' then ((v - o) - x).abs <= EPS
      when 'decby' then ((o - v) - x).abs <= EPS
      else false
      end
    rescue Exception
      false
    end
  end

  def self.read_leaf(path)
    resolve(path)
  rescue Exception
    nil
  end

  def self.m_firstScan(a)
    t0 = now_ms
    items = []
    t = a['type']
    mode = a['mode']
    res = walk(roots) { |p, v| items << [p, v] if match(mode, t, v, v, a['value'], a['value2'], a) }
    S['scan'] = { 'type' => t, 'items' => items }
    { 'count' => items.size, 'scanned' => res['count'], 'truncated' => res['truncated'], 'ms' => now_ms - t0 }
  end

  # ---- Escaneo por partes: scanBegin('first'|'next', args) y luego scanStep(ms) hasta done
  def self.m_scanBegin(kind, a)
    t0 = now_ms
    if kind == 'next'
      unless S['scan']
        S['job'] = nil
        return { 'ok' => false, 'error' => 'noscan' }
      end
      S['job'] = { 'kind' => 'next', 'a' => a, 'i' => 0, 'out' => [], 't0' => t0 }
      return { 'ok' => true }
    end
    items = []
    t = a['type']
    mode = a['mode']
    w = Walker.new(roots, MAX_DEPTH, MAX_LEAVES) { |p, v| items << [p, v] if match(mode, t, v, v, a['value'], a['value2'], a) }
    S['job'] = { 'kind' => 'first', 'a' => a, 'items' => items, 'w' => w, 't0' => t0 }
    { 'ok' => true }
  end

  def self.m_scanStep(ms = 12)
    jb = S['job']
    return { 'done' => true, 'error' => 'nojob' } unless jb
    ms = [[(ms || 12).to_i, 5].max, 200].min
    deadline = now_ms + ms
    a = jb['a']
    if jb['kind'] == 'snap'
      w = jb['w']
      return { 'done' => false, 'scanned' => jb['map'].size, 'found' => jb['map'].size } unless w.run(deadline)
      S['snaps'][jb['slot']] = jb['map']
      S['job'] = nil
      return { 'done' => true, 'scanned' => jb['map'].size, 'found' => jb['map'].size,
               'snap' => { 'count' => jb['map'].size, 'truncated' => w.truncated } }
    end
    if jb['kind'] == 'first'
      w = jb['w']
      return { 'done' => false, 'scanned' => w.count, 'found' => jb['items'].size } unless w.run(deadline)
      S['scan'] = { 'type' => a['type'], 'items' => jb['items'] }
      S['job'] = nil
      return { 'done' => true, 'scanned' => w.count, 'found' => jb['items'].size,
               'result' => { 'count' => jb['items'].size, 'scanned' => w.count, 'truncated' => w.truncated,
                             'ms' => now_ms - jb['t0'] } }
    end
    sc = S['scan']
    items = sc['items']
    while jb['i'] < items.size
      if jb['i'] % 256 == 0 && now_ms > deadline
        return { 'done' => false, 'scanned' => jb['i'], 'total' => items.size, 'found' => jb['out'].size }
      end
      it = items[jb['i']]
      jb['i'] += 1
      v = read_leaf(it[0])
      if match(a['mode'], sc['type'], v, it[1], a['value'], a['value2'], a)
        it[2] = it[1]
        it[1] = v
        jb['out'] << it
      end
    end
    sc['items'] = jb['out']
    S['job'] = nil
    { 'done' => true, 'scanned' => items.size, 'total' => items.size, 'found' => jb['out'].size,
      'result' => { 'count' => jb['out'].size, 'ms' => now_ms - jb['t0'] } }
  end

  def self.m_scanCancel
    S['job'] = nil
    true
  end

  # Foto A/B por partes (se avanza con scanStep)
  def self.m_snapBegin(slot)
    m = {}
    w = Walker.new(roots, MAX_DEPTH, MAX_LEAVES) do |p, v|
      m[pkey(p)] = [p, v] unless v.is_a?(String) && v.size > 200
    end
    S['job'] = { 'kind' => 'snap', 'slot' => (slot == 'B' ? 'B' : 'A'), 'map' => m, 'w' => w, 'a' => {}, 't0' => now_ms }
    { 'ok' => true }
  end

  def self.m_nextScan(a)
    sc = S['scan']
    return { 'count' => 0, 'error' => 'noscan' } unless sc
    t0 = now_ms
    out = []
    sc['items'].each do |it|
      v = read_leaf(it[0])
      if match(a['mode'], sc['type'], v, it[1], a['value'], a['value2'], a)
        # it[1] = referencia para el proximo filtro; it[2] = valor antes de este filtro (columna Anterior)
        it[2] = it[1]
        it[1] = v
        out << it
      end
    end
    sc['items'] = out
    { 'count' => out.size, 'ms' => now_ms - t0 }
  end

  def self.m_resetScan
    S['scan'] = nil
    true
  end

  def self.m_results(offset, count)
    sc = S['scan']
    return { 'total' => 0, 'rows' => [] } unless sc
    rows = []
    i = offset
    last = [sc['items'].size, offset + count].min
    while i < last
      it = sc['items'][i]
      p = it[0]
      o = it.size > 2 ? it[2] : it[1]
      rows << { 'i' => i, 'path' => p, 'pathText' => fmt_path(p), 'label' => label(p),
                'value' => short(read_leaf(p)), 'previous' => short(o), 'locked' => S['locks'].key?(pkey(p)) }
      i += 1
    end
    { 'total' => sc['items'].size, 'rows' => rows }
  end

  # -------------------------------------------------------------- leer / escribir / congelar

  # Texto del usuario -> valor del tipo actual. :__wct_bad = no se puede convertir (falla la escritura).
  NUM_RX = /\A[-+]?(\d+([.,]\d*)?|[.,]\d+)([eE][-+]?\d+)?\z/ unless const_defined?(:NUM_RX)

  def self.coerce(path, value)
    cur = read_leaf(path)
    if value.is_a?(String)
      s = value.strip
      if cur == true || cur == false
        d = s.downcase
        return true if %w(true 1 on si yes).include?(d) || d == t('s\u00ed')
        return false if %w(false 0 off no).include?(d)
        return :__wct_bad
      elsif cur.is_a?(Integer) || cur.is_a?(Float)
        return :__wct_bad unless s =~ NUM_RX
        f = s.tr(',', '.').to_f
        # RGSS usa enteros (HP, oro...): 12,5 se redondea si el valor actual es entero
        return cur.is_a?(Integer) ? (s =~ /\A[-+]?\d+\z/ ? s.to_i : f.round) : f
      end
      return u8(value.dup)
    end
    # RGSS usa enteros (HP, oro...): un 100.0 que llega de Web CT se guarda como 100
    return value.round if value.is_a?(Float) && cur.is_a?(Integer)
    value
  end

  def self.m_read(paths)
    paths.map do |p|
      ok = true
      v = begin
        resolve(p)
      rescue Exception
        ok = false
        nil
      end
      { 'value' => leaf?(v) ? short(v) : nil, 'exists' => ok, 'locked' => S['locks'].key?(pkey(p)), 'label' => label(p) }
    end
  end

  # Valor completo (sin recortar) para recordar congelados
  def self.m_readRaw(path)
    v = resolve(path)
    { 'exists' => true, 'value' => leaf?(v) ? v : nil }
  rescue Exception
    { 'exists' => false, 'value' => nil }
  end

  def self.m_write(path, value)
    value = coerce(path, value)
    return false if value == :__wct_bad
    assign(path, value)
    lk = S['locks'][pkey(path)]
    lk['value'] = value if lk
    true
  rescue Exception
    false
  end

  # Primero se aplica; solo si funciona queda congelado (sin ordenes pendientes que se apliquen luego)
  def self.m_lock(path, value = nil)
    v = value.nil? ? read_leaf(path) : coerce(path, value)
    return false if v.nil? || v == :__wct_bad
    assign(path, v)
    S['locks'][pkey(path)] = { 'path' => path, 'value' => v }
    true
  rescue Exception
    false
  end

  def self.m_unlock(path)
    !S['locks'].delete(pkey(path)).nil?
  end

  def self.m_unlockAll
    S['locks'] = {}
    true
  end

  def self.relock(path)
    lk = S['locks'][pkey(path)]
    lk['value'] = read_leaf(path) if lk
  end

  def self.apply_locks
    S['locks'].each_value do |lk|
      cur = read_leaf(lk['path'])
      next if cur.nil?
      next if cur == lk['value']
      log_write(lk['path'], lk['value'], cur, where_now, true)
      begin
        assign(lk['path'], lk['value'])
      rescue Exception
      end
    end
  end

  # -------------------------------------------------------------- origen de los cambios

  def self.ce_of(list)
    unless S['cemap']
      return nil unless defined?($data_common_events) && $data_common_events.is_a?(Array)
      m = {}
      $data_common_events.each_with_index do |ce, i|
        m[ce.list.object_id] = i if ce && ce.respond_to?(:list) && ce.list
      end
      S['cemap'] = m
    end
    S['cemap'][list.object_id]
  end

  # Origen: el comando de evento que se esta ejecutando; si no hay ninguno, el ultimo que corrio
  # en este fotograma o el anterior (los cambios a @gold, @hp... se detectan al final del fotograma).
  def self.where_now
    it = S['ctx']
    idx = it ? it.instance_variable_get('@index') : nil
    unless it
      last = S['last']
      if last && S['frame'] - last[2] <= 1
        it = last[0]
        idx = last[1]
      end
    end
    return L('script / sistema', 'script / system') unless it
    info = S['ce'][it.object_id]
    line = ((idx || 0) + 1).to_s
    if info && info[0]
      ce = info[0]
      nm = ''
      nm = $data_common_events[ce].name.to_s rescue ''
      return L('EC ', 'CE ') + ce.to_s + (nm.empty? ? '' : " (#{nm})") + L(' \u00b7 l\u00ednea ', ' \u00b7 line ') + line
    end
    ev = it.instance_variable_get('@event_id').to_i
    map = (it.instance_variable_get('@map_id') || ($game_map ? $game_map.map_id : 0)).to_i
    if ev > 0
      nm = ''
      begin
        e = $game_map.events[ev]
        nm = e.instance_variable_get('@event').name.to_s if e
      rescue Exception
      end
      return L('Evento ', 'Event ') + ev.to_s + (nm.empty? ? '' : " (#{nm})") + t(' \u00b7 ') +
             L('Mapa ', 'Map ') + map.to_s + L(' \u00b7 l\u00ednea ', ' \u00b7 line ') + line
    end
    L('Evento de batalla / otro', 'Battle event / other') + L(' \u00b7 l\u00ednea ', ' \u00b7 line ') + line
  rescue Exception
    '-'
  end

  # -------------------------------------------------------------- monitor

  def self.log_write(path, old, new, src, blocked)
    return unless S['watch']
    pt = fmt_path(path)
    log = S['log']
    last = log[-1]
    if last && last['pathText'] == pt && last['blocked'] == blocked && (blocked || last['src'] == src)
      S['seq'] += 1
      last['val'] = short(new)
      last['t'] = now_ms
      last['n'] = S['seq']
      last['src'] = src
      last['count'] += 1
      return
    end
    S['seq'] += 1
    log << { 'k' => S['seq'], 'n' => S['seq'], 't' => now_ms, 'path' => path, 'pathText' => pt,
             'label' => label(path), 'old' => short(old), 'val' => short(new), 'src' => src,
             'blocked' => blocked, 'count' => 1 }
    log.slice!(0, log.size - 3000) if log.size > 3000
  end

  # Llamado desde Game_Variables#[]= / Game_Switches#[]=
  def self.on_set(obj, root, id, value)
    return yield if S['bypass'] || !id.is_a?(Integer)
    path = [root, id]
    lk = S['locks'].empty? ? nil : S['locks'][pkey(path)]
    if lk
      log_write(path, lk['value'], value, where_now, true) if value != lk['value']
      return lk['value']
    end
    return yield unless S['watch']
    old = obj[id]
    r = yield
    nv = obj[id]
    log_write(path, old, nv, where_now, false) if old != nv
    r
  end

  POLL_ROOTS = %w($game_party $game_actors $game_system $game_troop $game_timer) unless const_defined?(:POLL_ROOTS)

  def self.poll_monitor
    snap = {}
    prev = S['poll']
    src = nil
    check = lambda do |p, v|
      k = pkey(p)
      snap[k] = v
      if prev && prev.key?(k) && prev[k] != v && !S['locks'].key?(k)
        src ||= L('detectado en ', 'detected at ') + where_now   # por sondeo: donde se noto, no quien lo hizo
        log_write(p, prev[k], v, src, false)
      end
    end
    rs = POLL_ROOTS.select { |g| !(eval(g) rescue nil).nil? }.map { |g| [g] }
    walk(rs, 4, 20000) { |p, v| check.call(p, v) }
    S['extra'].each do |k, p|
      next if snap.key?(k) || p[0] =~ /\A\$game_(variables|switches)\z/
      v = read_leaf(p)
      check.call(p, v) if leaf?(v)
    end
    S['poll'] = snap
  end

  def self.m_watch(on)
    S['watch'] = on ? true : false
    S['poll'] = nil
    S['watch']
  end

  def self.m_watchPaths(paths)
    h = {}
    (paths || []).each { |p| h[pkey(p)] = p if p.is_a?(Array) && !p.empty? }
    S['extra'] = h
    true
  end

  def self.m_logSince(n)
    S['log'].select { |e| e['n'] > n }
  end

  def self.m_clearLog
    S['log'] = []
    true
  end

  # -------------------------------------------------------------- variables / comparar

  def self.m_vars(kind)
    rows = []
    if kind == 'var' || kind == 'sw'
      names = sys_names(kind)
      root = kind == 'sw' ? '$game_switches' : '$game_variables'
      obj = (eval(root) rescue nil)
      i = 1
      while i < names.size
        path = [root, i]
        v = obj ? obj[i] : (kind == 'sw' ? false : 0)
        v = (kind == 'sw' ? false : 0) if v.nil?
        rows << { 'id' => i, 'name' => names[i].to_s, 'value' => short(v), 'path' => path,
                  'locked' => S['locks'].key?(pkey(path)) }
        i += 1
      end
    end
    rows
  end

  def self.m_snapshot(slot)
    m = {}
    res = walk(roots) do |p, v|
      next if v.is_a?(String) && v.size > 200
      m[pkey(p)] = [p, v]
    end
    S['snaps'][slot == 'B' ? 'B' : 'A'] = m
    { 'count' => m.size, 'truncated' => res['truncated'] }
  end

  def self.m_diff(limit = 5000)
    a = S['snaps']['A']
    b = S['snaps']['B']
    return { 'total' => 0, 'rows' => [], 'missing' => a.nil? ? 'A' : 'B' } if a.nil? || b.nil?
    rows = []
    total = 0
    push = lambda do |p, va, vb|
      total += 1
      rows << { 'path' => p, 'pathText' => fmt_path(p), 'label' => label(p), 'a' => short(va), 'b' => short(vb) } if rows.size < limit
    end
    b.each do |k, pv|
      if !a.key?(k) then push.call(pv[0], nil, pv[1])
      elsif a[k][1] != pv[1] then push.call(pv[0], a[k][1], pv[1])
      end
    end
    a.each { |k, pv| push.call(pv[0], pv[1], nil) unless b.key?(k) }
    { 'total' => total, 'rows' => rows }
  end

  # -------------------------------------------------------------- donde se usa una variable / interruptor
  # Eventos comunes, tropas y mapas (cargados con load_data: sirve aunque el juego este cifrado),
  # con las lineas de dialogo de alrededor (en un juego traducido ya estan en tu idioma).

  OPS_SET = ['=', '+=', '-=', '*=', '/=', '%='] unless const_defined?(:OPS_SET)
  OPS_CMP = ['==', '>=', '<=', '>', '<', '!='] unless const_defined?(:OPS_CMP)

  def self.data_ext
    ['rxdata', 'rvdata', 'rvdata2'][rgss - 1]
  end

  def self.clean_text(t)
    t.to_s.gsub(/\\[A-Za-z]+\[[^\]]*\]/, '').gsub(/\\[{}.|!><^$]/, '').strip
  end

  def self.cmd_text(c, first_line_code)
    p = c.parameters
    return clean_text(p[0]) if c.code == 401 || (c.code == first_line_code && p[0].is_a?(String))
    return '[' + p[0].map { |x| clean_text(x) }.join(' / ') + ']' if c.code == 102 && p[0].is_a?(Array)
    nil
  end

  def self.near_text(list, i)
    first = rgss == 1 ? 101 : -1   # en XP la primera linea va en el 101
    before = []
    after = []
    j = i - 1
    while j >= 0 && j >= i - 15 && before.size < 2
      tx = cmd_text(list[j], first)
      before.unshift(tx) if tx
      j -= 1
    end
    j = i + 1
    while j < list.size && j <= i + 15 && after.size < 2
      tx = cmd_text(list[j], first)
      after << tx if tx
      j += 1
    end
    (before + after).select { |x| !x.empty? }
  end

  def self.operand122(p)
    case p[3]
    when 0 then p[4].to_s
    when 1 then 'V' + p[4].to_s
    when 2 then "rand(#{p[4]}~#{p[5]})"
    else '...'
    end
  end

  def self.scan_list(list, kind, id, where, out)
    return unless list.is_a?(Array)
    rx = kind == 'var' ? /\$game_variables\[\s*#{id}\s*\]/ : /\$game_switches\[\s*#{id}\s*\]/
    list.each_with_index do |c, i|
      p = c.parameters || []
      what = nil
      if kind == 'var'
        if c.code == 122 && id >= p[0] && id <= p[1]
          what = (OPS_SET[p[2]] || '?') + ' ' + operand122(p)
        elsif c.code == 122 && p[3] == 1 && p[4] == id
          what = L('se lee para V', 'read into V') + p[0].to_s
        elsif c.code == 111 && p[0] == 1 && p[1] == id
          what = L('si ', 'if ') + "V#{id} " + (OPS_CMP[p[4]] || '?') + ' ' + (p[2] == 0 ? p[3].to_s : 'V' + p[3].to_s)
        elsif c.code == 111 && p[0] == 1 && p[2] == 1 && p[3] == id
          what = L('se compara con V', 'compared with V') + p[1].to_s
        elsif (c.code == 355 || c.code == 655) && p[0].to_s =~ rx
          what = 'script: ' + p[0].to_s.strip[0, 60]
        end
      else
        if c.code == 121 && id >= p[0] && id <= p[1]
          what = '= ' + (p[2] == 0 ? 'ON' : 'OFF')
        elsif c.code == 111 && p[0] == 0 && p[1] == id
          what = L('si ', 'if ') + "S#{id} " + (p[2] == 0 ? 'ON' : 'OFF')
        elsif (c.code == 355 || c.code == 655) && p[0].to_s =~ rx
          what = 'script: ' + p[0].to_s.strip[0, 60]
        end
      end
      out << { 'where' => where, 'line' => i + 1, 'what' => what, 'text' => near_text(list, i) } if what
    end
  end

  def self.page_cond(cnd, kind, id, where, out)
    return unless cnd
    if kind == 'var' && cnd.variable_valid && cnd.variable_id == id
      out << { 'where' => where, 'line' => 0, 'text' => [],
               'what' => L('condici\u00f3n de p\u00e1gina: V', 'page condition: V') + "#{id} >= #{cnd.variable_value}" }
    end
    if kind == 'sw' && ((cnd.switch1_valid && cnd.switch1_id == id) || (cnd.switch2_valid && cnd.switch2_id == id))
      out << { 'where' => where, 'line' => 0, 'text' => [],
               'what' => L('condici\u00f3n de p\u00e1gina: S', 'page condition: S') + "#{id} ON" }
    end
  end

  def self.m_varUsage(kind, id, limit = 200)
    out = []
    (($data_common_events || []).compact).each do |ce|
      where = L('EC ', 'CE ') + ce.id.to_s + (ce.name.to_s.empty? ? '' : " (#{ce.name})")
      if kind == 'sw' && ce.trigger.to_i > 0 && ce.switch_id == id
        out << { 'where' => where, 'line' => 0, 'text' => [],
                 'what' => L('activa el evento com\u00fan', 'triggers the common event') }
      end
      scan_list(ce.list, kind, id, where, out)
    end
    (($data_troops || []).compact).each do |tr|
      (tr.pages || []).each_with_index do |pg, pi|
        scan_list(pg.list, kind, id, L('Tropa ', 'Troop ') + "#{tr.id} (#{tr.name}) " + t(' \u00b7 ') + L('p\u00e1g. ', 'page ') + (pi + 1).to_s, out)
      end
    end
    infos = (load_data("Data/MapInfos.#{data_ext}") rescue {})
    S['maps'] ||= {}
    maps = 0
    infos.keys.sort.each do |mid|
      break if out.size >= limit
      map = S['maps'].key?(mid) ? S['maps'][mid] : (S['maps'][mid] = (load_data(sprintf("Data/Map%03d.#{data_ext}", mid)) rescue nil))
      next unless map && map.events
      maps += 1
      map.events.keys.sort.each do |eid|
        ev = map.events[eid]
        (ev.pages || []).each_with_index do |pg, pi|
          where = L('Mapa ', 'Map ') + "#{mid} (#{infos[mid].name})" + t(' \u00b7 ') + "EV#{eid} #{ev.name}" + t(' \u00b7 ') +
                  L('p\u00e1g. ', 'page ') + (pi + 1).to_s
          page_cond(pg.condition, kind, id, where, out)
          scan_list(pg.list, kind, id, where, out)
        end
      end
    end
    { 'supported' => true, 'total' => out.size, 'rows' => out[0, limit], 'maps' => maps }
  end

  # -------------------------------------------------------------- grupo (panel "Grupo")

  def self.members
    return [] unless $game_party
    $game_party.respond_to?(:members) ? $game_party.members : ($game_party.instance_variable_get('@actors') || [])
  end

  def self.first_of(o, *names)
    names.each { |n| return o.__send__(n) if o.respond_to?(n) }
    0
  end

  def self.item_count(kind, item)
    p = $game_party
    return p.item_number(item) if rgss >= 2
    case kind
    when 'weapon' then p.weapon_number(item.id)
    when 'armor' then p.armor_number(item.id)
    else p.item_number(item.id)
    end
  end

  def self.rm_db(kind)
    kind == 'weapon' ? $data_weapons : kind == 'armor' ? $data_armors : $data_items
  end

  def self.m_rmParty
    return nil unless $game_party && $game_actors
    actors = members.map do |a|
      { 'id' => first_of(a, :id, :actor_id), 'name' => a.name.to_s, 'level' => a.level,
        'hp' => a.hp, 'mhp' => first_of(a, :mhp, :maxhp), 'mp' => first_of(a, :mp, :sp),
        'mmp' => first_of(a, :mmp, :maxmp, :maxsp), 'tp' => (a.respond_to?(:tp) ? a.tp.to_i : 0),
        'exp' => (a.exp rescue 0) }
    end
    inv = []
    %w(item weapon armor).each do |kind|
      db = rm_db(kind) || []
      db.each_with_index do |it, i|
        next if i == 0 || it.nil? || it.name.to_s.empty?
        inv << { 'kind' => kind, 'id' => i, 'name' => it.name.to_s, 'count' => (item_count(kind, it) rescue 0) }
      end
    end
    maxg = $game_party.respond_to?(:max_gold) ? $game_party.max_gold : 9999999
    { 'gold' => $game_party.gold, 'maxGold' => maxg, 'actors' => actors, 'inv' => inv }
  end

  def self.m_rmSetGold(n)
    p = $game_party
    bypass { p.gain_gold(n.to_i - p.gold) }
    relock(['$game_party', '@gold'])
    p.gold
  end

  def self.m_rmSetItem(kind, id, count)
    item = (rm_db(kind) || [])[id]
    return -1 unless item
    p = $game_party
    delta = count.to_i - item_count(kind, item)
    bypass do
      if rgss >= 2 then p.gain_item(item, delta)
      elsif kind == 'weapon' then p.gain_weapon(id, delta)
      elsif kind == 'armor' then p.gain_armor(id, delta)
      else p.gain_item(id, delta)
      end
    end
    relock(['$game_party', '@' + (kind == 'item' ? 'items' : kind + 's'), id])
    item_count(kind, item)
  end

  def self.m_rmSetActor(id, field, value)
    a = $game_actors[id]
    v = value.to_f
    return false unless a && v == v
    n = v.round
    bypass do
      case field
      when 'level' then a.respond_to?(:change_level) ? a.change_level([1, n].max, false) : a.level = [1, n].max
      when 'exp' then a.respond_to?(:change_exp) ? a.change_exp([0, n].max, false) : a.exp = [0, n].max
      when 'hp' then a.hp = n
      when 'mp' then a.respond_to?(:mp=) ? a.mp = n : a.sp = n
      when 'tp' then return false unless a.respond_to?(:tp=); a.tp = n
      else return false
      end
      a.refresh if a.respond_to?(:refresh)
    end
    %w(@hp @mp @sp @tp @level @exp).each { |iv| relock(['$game_actors', id, iv]) }
    true
  end

  # -------------------------------------------------------------- info / consola

  def self.title
    if defined?($data_system) && $data_system && $data_system.respond_to?(:game_title)
      s = $data_system.game_title.to_s
      return s unless s.empty?
    end
    t(S['title'])
  rescue Exception
    t(S['title'])
  end

  def self.engine
    ['RGSS1 (RPG Maker XP)', 'RGSS2 (RPG Maker VX)', 'RGSS3 (RPG Maker VX Ace)'][rgss - 1]
  end

  def self.m_info
    map = ($game_map ? $game_map.map_id.to_i : 0) rescue 0
    { 'profile' => 'rgss', 'title' => title, 'url' => 'rgss://', 'engine' => engine,
      'inGame' => !$game_party.nil? && map > 0, 'mapId' => map, 'exe' => nil, 'dir' => t(S['dir']),
      'instance' => S['iid'] }
  end

  def self.m_eval(code)
    r = eval(u8(code.to_s), TOPLEVEL_BINDING, 'WebCT')
    s = r.nil? ? 'nil' : (r.is_a?(String) ? r : r.inspect)
    s.size > 200000 ? s[0, 200000] + "\n..." : s
  rescue Exception => e
    t('\u2716 ') + "#{e.class}: #{e.message}"
  end

  def self.m_setLang(l)
    S['lang'] = l == 'en' ? 'en' : 'es'
  end

  METHODS = %w(info firstScan nextScan scanBegin scanStep scanCancel snapBegin resetScan results read readRaw write lock unlock unlockAll vars watch
               watchPaths logSince clearLog snapshot diff eval setLang rmParty rmSetGold rmSetItem
               rmSetActor varUsage) unless const_defined?(:METHODS)

  # -------------------------------------------------------------- autenticacion por reto
  # hello devuelve un nonce; la conexion se autoriza con auth(HMAC-SHA256(clave, nonce:puerto)).
  # La clave nunca viaja. RGSS no trae Digest/OpenSSL: SHA-256 en Ruby puro (Ruby 1.8 / 1.9).

  SHA_K = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2
  ] unless const_defined?(:SHA_K)
  M32 = 0xffffffff unless const_defined?(:M32)

  def self.rotr(x, n)
    ((x >> n) | (x << (32 - n))) & M32
  end

  # bytes: arreglo de enteros 0..255 -> arreglo de 32 bytes
  def self.sha256_bytes(bytes)
    msg = bytes.dup
    bitlen = msg.size * 8
    msg << 0x80
    msg << 0 while msg.size % 64 != 56
    7.downto(0) { |i| msg << ((bitlen >> (8 * i)) & 0xff) }
    h = [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]
    w = Array.new(64, 0)
    off = 0
    while off < msg.size
      t = 0
      while t < 16
        b = off + t * 4
        w[t] = (msg[b] << 24) | (msg[b + 1] << 16) | (msg[b + 2] << 8) | msg[b + 3]
        t += 1
      end
      while t < 64
        s0 = rotr(w[t - 15], 7) ^ rotr(w[t - 15], 18) ^ (w[t - 15] >> 3)
        s1 = rotr(w[t - 2], 17) ^ rotr(w[t - 2], 19) ^ (w[t - 2] >> 10)
        w[t] = (w[t - 16] + s0 + w[t - 7] + s1) & M32
        t += 1
      end
      a, b2, c, d, e, f, g, hh = h
      t = 0
      while t < 64
        s1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25)
        ch = (e & f) ^ ((~e & M32) & g)
        t1 = (hh + s1 + ch + SHA_K[t] + w[t]) & M32
        s0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22)
        maj = (a & b2) ^ (a & c) ^ (b2 & c)
        t2 = (s0 + maj) & M32
        hh = g
        g = f
        f = e
        e = (d + t1) & M32
        d = c
        c = b2
        b2 = a
        a = (t1 + t2) & M32
        t += 1
      end
      h = [(h[0] + a) & M32, (h[1] + b2) & M32, (h[2] + c) & M32, (h[3] + d) & M32,
           (h[4] + e) & M32, (h[5] + f) & M32, (h[6] + g) & M32, (h[7] + hh) & M32]
      off += 64
    end
    h.pack('N8').unpack('C*')
  end

  def self.hmac_sha256_hex(key, msg)
    k = key.unpack('C*')
    k = sha256_bytes(k) if k.size > 64
    k += [0] * (64 - k.size)
    ipad = k.map { |x| x ^ 0x36 }
    opad = k.map { |x| x ^ 0x5c }
    inner = sha256_bytes(ipad + msg.unpack('C*'))
    sha256_bytes(opad + inner).pack('C*').unpack('H*')[0]
  end

  def self.new_nonce
    s = ''
    16.times { s << sprintf('%02x', rand(256)) }
    s
  end

  def self.same?(a, b)
    a = a.to_s
    b = b.to_s
    return false if a.size != b.size
    diff = 0
    i = 0
    while i < a.size
      diff |= a[i, 1].unpack('C')[0] ^ b[i, 1].unpack('C')[0]
      i += 1
    end
    diff == 0
  end

  def self.handle(line, cl = nil)
    req = parse_json(line)
    return nil unless req.is_a?(Hash)
    cl ||= {}
    cl['nonce'] ||= new_nonce
    id = req['id']
    m = req['m'].to_s
    key = S['key'].to_s
    if m == 'auth'
      got = (req['a'] || [])[0].to_s
      cl['auth'] = !key.empty? && same?(got, hmac_sha256_hex(key, "#{cl['nonce']}:#{S['port']}"))
      return cl['auth'] ? { 'id' => id, 'ok' => true, 'r' => true } : { 'id' => id, 'ok' => false, 'e' => 'auth' }
    end
    unless cl['auth']
      # sin autenticar: solo el saludo con el reto; lo demas no recibe respuesta
      return m == 'hello' ? { 'id' => id, 'ok' => true, 'r' => { 'engine' => 'rgss', 'auth' => false, 'nonce' => cl['nonce'] } } : nil
    end
    if m == 'hello'
      return { 'id' => id, 'ok' => true, 'r' => { 'engine' => 'rgss', 'version' => '1.5.0', 'title' => title,
                                                   'dir' => t(S['dir']), 'rgss' => rgss, 'auth' => true } }
    end
    return { 'id' => id, 'ok' => false, 'e' => 'unknown method ' + m } unless METHODS.include?(m)
    begin
      { 'id' => id, 'ok' => true, 'r' => __send__('m_' + m, *(req['a'] || [])) }
    rescue Exception => e
      { 'id' => id, 'ok' => false, 'e' => "#{e.class}: #{e.message}" }
    end
  rescue Exception
    nil
  end

  # -------------------------------------------------------------- red: Winsock (RGSS) o socket (pruebas)

  class WinNet
    FIONBIO = 0x8004667E - 0x100000000 unless const_defined?(:FIONBIO)

    def initialize(port)
      @startup = Win32API.new('ws2_32', 'WSAStartup', 'ip', 'i')
      @socket = Win32API.new('ws2_32', 'socket', 'iii', 'i')
      @bind = Win32API.new('ws2_32', 'bind', 'ipi', 'i')
      @listen = Win32API.new('ws2_32', 'listen', 'ii', 'i')
      @ioctl = Win32API.new('ws2_32', 'ioctlsocket', 'iip', 'i')
      @accept = Win32API.new('ws2_32', 'accept', 'iii', 'i')
      @recv = Win32API.new('ws2_32', 'recv', 'ipii', 'i')
      @send = Win32API.new('ws2_32', 'send', 'ipii', 'i')
      @close = Win32API.new('ws2_32', 'closesocket', 'i', 'i')
      @err = Win32API.new('ws2_32', 'WSAGetLastError', '', 'i')
      @sockopt = Win32API.new('ws2_32', 'setsockopt', 'iiipi', 'i')
      @startup.call(0x0202, "\0" * 512)
      @srv = @socket.call(2, 1, 6)
      raise 'socket' if @srv == -1
      addr = [2, port, 127, 0, 0, 1].pack('vnC4') + "\0" * 8
      raise 'bind' if @bind.call(@srv, addr, 16) != 0
      @listen.call(@srv, 8)
      nonblock(@srv)
    end

    def nonblock(s)
      @ioctl.call(s, FIONBIO, [1].pack('L'))
    end

    def accept
      c = @accept.call(@srv, 0, 0)
      return nil if c == -1
      nonblock(c)
      # TCP_NODELAY: las respuestas son cortas; sin esto Windows las retiene (Nagle + ACK diferido)
      @sockopt.call(c, 6, 1, [1].pack('l'), 4) rescue nil
      c
    end

    # nil = cerrado, '' = sin datos
    def read(c)
      buf = "\0" * 8192
      n = @recv.call(c, buf, buf.size, 0)
      return nil if n == 0
      if n < 0
        return '' if @err.call == 10035
        return nil
      end
      buf[0, n]
    end

    # devuelve lo que no se pudo enviar todavia
    def write(c, data)
      n = @send.call(c, data, data.size, 0)
      return data if n < 0 && @err.call == 10035
      return '' if n < 0
      data[n, data.size - n] || ''
    end

    def close(c)
      @close.call(c)
    end
  end

  class RubyNet
    def initialize(port)
      require 'socket'
      @srv = TCPServer.new('127.0.0.1', port)
    end

    def accept
      c = @srv.accept_nonblock
      c.setsockopt(Socket::IPPROTO_TCP, Socket::TCP_NODELAY, 1) rescue nil
      c
    rescue Exception
      nil
    end

    def read(c)
      c.read_nonblock(8192)
    rescue EOFError
      nil
    rescue IO::WaitReadable
      ''
    rescue Exception
      nil
    end

    def write(c, data)
      n = c.write_nonblock(data)
      data[n, data.size - n] || ''
    rescue IO::WaitWritable
      data
    rescue Exception
      ''
    end

    def close(c)
      c.close
    rescue Exception
    end
  end

  def self.net
    unless S['net']
      impl = defined?(Win32API) ? WinNet.new(S['port']) : RubyNet.new(S['port'])
      S['net'] = { 'impl' => impl, 'clients' => [] }
    end
    S['net']
  end

  def self.pump
    n = net
    impl = n['impl']
    if S['frame'] % 6 == 0
      while (c = impl.accept)
        n['clients'] << { 'sock' => c, 'in' => '', 'out' => '' }
      end
    end
    n['clients'].dup.each do |cl|
      dead = false
      unless cl['out'].empty?
        cl['out'] = impl.write(cl['sock'], cl['out'])
      end
      jobs = 0
      loop do
        d = impl.read(cl['sock'])
        if d.nil? then dead = true; break end
        break if d.empty?
        cl['in'] << d
      end
      while jobs < 30 && (i = cl['in'].index("\n"))
        line = cl['in'][0, i]
        cl['in'] = cl['in'][i + 1, cl['in'].size] || ''
        jobs += 1
        resp = handle(line, cl)
        cl['out'] << (j(resp) + "\n") if resp
      end
      cl['out'] = impl.write(cl['sock'], cl['out']) unless cl['out'].empty?
      if dead
        impl.close(cl['sock'])
        n['clients'].delete(cl)
      end
    end
  end

  # -------------------------------------------------------------- ganchos del juego

  def self.install_hooks
    return unless defined?(Game_Variables)
    S['hooked'] = true
    S['ce'] = {}
    if defined?(Game_Variables)
      Game_Variables.class_eval do
        alias_method :__wct_set, :[]=
        def []=(id, value)
          WebCT.on_set(self, '$game_variables', id, value) { __wct_set(id, value) }
        end
      end
    end
    if defined?(Game_Switches)
      Game_Switches.class_eval do
        alias_method :__wct_set, :[]=
        def []=(id, value)
          WebCT.on_set(self, '$game_switches', id, value) { __wct_set(id, value) }
        end
      end
    end
    if defined?(Game_Interpreter) || defined?(Interpreter)
      k = defined?(Game_Interpreter) ? Game_Interpreter : Interpreter
      k.class_eval do
        alias_method :__wct_setup, :setup
        def setup(list, *rest)
          r = __wct_setup(list, *rest)
          begin
            h = $__wct['ce']
            h.clear if h.size > 500
            h[object_id] = [list ? WebCT.ce_of(list) : nil]
          rescue Exception
          end
          r
        end
        alias_method :__wct_exec, :execute_command
        def execute_command(*args)
          prev = $__wct['ctx']
          idx = @index
          $__wct['ctx'] = self
          begin
            __wct_exec(*args)
          ensure
            $__wct['ctx'] = prev
            $__wct['last'] = [self, idx, $__wct['frame']]
          end
        end
      end
    end
  rescue Exception
  end

  def self.frame
    S['frame'] += 1
    install_hooks unless S['hooked']
    pump
    apply_locks unless S['locks'].empty?
    # Sondeo adaptativo: si una pasada tarda, la siguiente se espacia (max. ~4 % del tiempo)
    if S['watch'] && S['frame'] % 20 == 0 && now_ms >= (S['poll_next'] || 0)
      t0 = now_ms
      begin
        poll_monitor
      rescue Exception
      end
      S['poll_next'] = now_ms + [2000, (now_ms - t0) * 25].min
    end
  rescue Exception
  end

  # -------------------------------------------------------------- cargador de los scripts originales

  def self.load_scripts
    scripts = load_data(t(S['orig']))
    $RGSS_SCRIPTS = scripts
    v = rgss
    scripts.each_with_index do |s, i|
      code = Zlib::Inflate.inflate(s[2])
      u8(code)
      s[3] = code if s.size <= 3
      name = v == 3 ? sprintf('{%04d}', i) : sprintf('Section%03d', i)
      install_hooks if !S['hooked'] && code =~ /rgss_main|\$scene\.main|SceneManager\.run/
      eval(code, TOPLEVEL_BINDING, name)
    end
  end
end

class << Graphics
  unless method_defined?(:__wct_update)
    alias_method :__wct_update, :update
    def update
      __wct_update
      WebCT.frame
    end
  end
end

WebCT.load_scripts unless $__wct_test
