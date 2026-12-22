--!strict
-- L3: interfaces, generics, distinct ids (checked clean; erased output must run in Lua 5.5)
                              
                               

                    
                     
                     
   

                                 
            
                
             
                                  
   

                 
            
                       
                                       
   

local function newPool   ()         
  local pool          = {
    items = {},
    add = function(self, item   )         
      self.items[#self.items + 1] = item
      return #self.items
    end,
    find = function(self, pred                       )    
      for _, it in ipairs(self.items) do
        if pred(it) then return it end
      end
      return nil
    end,
  }
  return pool
end

local function map      (xs     , f              )     
  local out      = {}
  for i, x in ipairs(xs) do out[i] = f(x) end
  return out
end

local nextId = 0
local function spawn(tribe         , x         , z         )      
  nextId = nextId + 1
  return {
    id = nextId          , tribe = tribe, hp = 100, x = x, z = z,
    damage = function(self, amount         )         
      self.hp = self.hp - amount
      return self.hp <= 0
    end,
  }
end

local units = newPool        ()
local blue = 1           
units:add(spawn(blue, 3, 4))
units:add(spawn(blue, 5, 6))
local hurt = units:find(function(u) return u.x > 4 end)
if hurt then hurt:damage(30) end
local hps            = map(units.items, function(u) return u.hp end)
local labels           = map(hps, function(h) return "hp=" .. h end)
table.sort(labels, function(a, b) return a > b end)
local ids                                           = { first = units.items[1].id }
print(table.concat(labels, ","), ids.first)
return { units = units, spawn = spawn }
