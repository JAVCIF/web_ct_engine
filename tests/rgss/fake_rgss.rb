# Imita el reproductor RGSS3 lo justo para probar el puente: lee Game.ini, carga "Scripts="
# con load_data y evalúa cada script. Uso:  ruby fake_rgss.rb <carpeta_del_juego> [--make-scripts]
require 'zlib'

GAME_DIR = ARGV[0]
Dir.chdir(GAME_DIR)

module RPG
  class BaseItem
    attr_accessor :id, :name
    def initialize(id, name) @id = id; @name = name end
  end
  class Item < BaseItem; end
  class Weapon < BaseItem; end
  class Armor < BaseItem; end
  class CommonEvent
    attr_accessor :name, :list
    def initialize(name, list) @name = name; @list = list end
  end
  class System
    attr_accessor :variables, :switches, :game_title
  end
end

module Graphics
  def self.update
    sleep(1.0 / 60)
  end
end

def rgss_main
  yield
end

def load_data(path)
  Marshal.load(File.binread(path.tr('\\', '/')))
end

# --------------------------------------------------------------- "scripts del juego" originales
ORIGINAL = [
  ['Game_Variables', <<~'RB'],
    class Game_Variables
      def initialize; @data = []; end
      def [](id); @data[id] || 0; end
      def []=(id, v); @data[id] = v; end
    end
  RB
  ['Game_Switches', <<~'RB'],
    class Game_Switches
      def initialize; @data = []; end
      def [](id); @data[id] || false; end
      def []=(id, v); @data[id] = v; end
    end
  RB
  ['Game_Actor', <<~'RB'],
    class Game_Battler
      attr_reader :hp, :mp
      def hp=(v); @hp = [[v, 0].max, mhp].min; end
      def mp=(v); @mp = [[v, 0].max, mmp].min; end
      def recover_all; @hp = mhp; @mp = mmp; end
    end
    class Game_Actor < Game_Battler
      attr_reader :id, :name, :level
      def initialize(id, name) @id = id; @name = name; @level = 1; @hp = 50; @mp = 10; @exp = { 1 => 0 }; @tp = 0; end
      def mhp; 500; end
      def mmp; 80; end
      def tp; @tp; end
      def tp=(v); @tp = v; end
      def exp; @exp[1]; end
      def change_level(l, show); @level = l; end
      def change_exp(e, show); @exp[1] = e; end
      def refresh; end
      def actor?; true; end
    end
    class Game_Actors
      def initialize; @data = []; end
      def [](id); @data[id] ||= Game_Actor.new(id, ['', 'Yuu', 'Mia'][id]); end
    end
  RB
  ['Game_Party', <<~'RB'],
    class Game_Party
      attr_reader :gold, :steps
      def initialize; @gold = 500; @steps = 0; @items = {}; @weapons = {}; @armors = {}; @actors = [1, 2]; end
      def members; @actors.map { |i| $game_actors[i] }; end
      def max_gold; 99_999_999; end
      def gain_gold(n); @gold = [[@gold + n, 0].max, max_gold].min; end
      def container(item)
        item.is_a?(RPG::Weapon) ? @weapons : item.is_a?(RPG::Armor) ? @armors : @items
      end
      def item_number(item); container(item)[item.id] || 0; end
      def gain_item(item, n)
        c = container(item)
        c[item.id] = [[item_number(item) + n, 0].max, 99].min
        c.delete(item.id) if c[item.id] == 0
      end
    end
  RB
  ['Game_Interpreter', <<~'RB'],
    class Game_Interpreter
      def initialize; @list = nil; @index = 0; @event_id = 0; @map_id = 0; end
      def setup(list, event_id = 0); @list = list; @index = 0; @event_id = event_id; @map_id = $game_map.map_id; end
      def running?; !@list.nil?; end
      def update
        return unless @list
        while @list && @index < @list.size
          execute_command
          @index += 1
        end
        @list = nil
      end
      def execute_command
        cmd = @list[@index]
        eval(cmd) if cmd.is_a?(String)
      end
    end
    class Game_Map
      attr_accessor :need_refresh
      def map_id; 3; end
    end
  RB
  ['Main', <<~'RB'],
    rgss_main do
      $data_system = RPG::System.new
      $data_system.variables = [nil, 'Oro extra', 'Afecto Mia'] + [''] * 22 + ['HP Yuu']
      $data_system.switches = [nil, 'Intro vista', 'Puerta abierta']
      $data_system.game_title = "Prueba RGSS ñ"
      $data_items = [nil, RPG::Item.new(1, 'Poción'), RPG::Item.new(2, 'Éter')]
      $data_weapons = [nil, RPG::Weapon.new(1, 'Espada')]
      $data_armors = [nil, RPG::Armor.new(1, 'Escudo')]
      drain = ['$game_variables[25] = 151', '$game_party.gain_gold(-1)']
      $data_common_events = [nil, nil, nil, nil, nil, nil, RPG::CommonEvent.new('Bajar HP', drain)]
      $game_variables = Game_Variables.new
      $game_switches = Game_Switches.new
      $game_actors = Game_Actors.new
      $game_party = Game_Party.new
      $game_map = Game_Map.new
      $game_variables[25] = 151
      ce = Game_Interpreter.new
      frame = 0
      until File.exist?('stop.txt')
        frame += 1
        if frame % 30 == 0
          ce.setup($data_common_events[6].list)   # evento común paralelo
          ce.update
        end
        Graphics.update
      end
    end
  RB
]

if ARGV.include?('--make-scripts')
  Dir.mkdir('Data') unless Dir.exist?('Data')
  data = ORIGINAL.each_with_index.map { |(n, c), i| [i + 1, n, Zlib::Deflate.deflate(c)] }
  File.binwrite('Data/Scripts.rvdata2', Marshal.dump(data))
  exit
end

ini = File.binread('Game.ini')
scripts = ini[/^Scripts=(.*?)\r?$/, 1]
$RGSS_SCRIPTS = load_data(scripts)
$RGSS_SCRIPTS.each do |s|
  code = Zlib::Inflate.inflate(s[2]).force_encoding('UTF-8')
  eval(code, TOPLEVEL_BINDING, s[1])
end
