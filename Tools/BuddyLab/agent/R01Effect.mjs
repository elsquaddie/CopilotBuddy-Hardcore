// Vocabulary of EffectLedger, ServiceEvidence and TradeEvidence. A label is
// compatible with a readback only for the action and result that can emit it.
// This checks the journal contract. Frame-derived checks remain independent.
const spell=['Cast','Heal','Stomp'],loot=['Interact','TakeLoot'];
const payment=['StockWater','StockReagent','BuyRecipe','BuyBag','Sell','Learn','StudySkill','TakeFlight'];
const physical=new Map(Object.entries({
  Melee:'auto_attack_started',Focus:'target_changed',Accept:'journal_added',
  Walk:'progress_yd',Kite:'progress_yd',Escape:'progress_yd',CloseRange:'progress_yd',
  Potion:'potion_used',Bandage:'bandage_applied',OpenAid:'first_aid_open',CloseAid:'first_aid_closed',
  MakeBandage:'bandage_made',Drink:'drinking',Eat:'eating',Halt:'halted',Mount:'mounted',
  TravelForm:'travel_form',Dismount:'dismounted',Hearth:'hearth_arrived',Fish:'bobber_created',
  OpenKitchen:'kitchen_open',CloseKitchen:'kitchen_closed',OpenFlight:'flight_open',
  CloseFlight:'flight_closed',SelectOffer:'offer_open',SelectTurnIn:'turn_in_open',
  Continue:'reward_open',LeaveLoot:'loot_closed',Close:'dialog_closed',LeaveService:'dialog_closed',
  Interact:'loot_received',TakeLoot:'loot_received'
}));
const service=new Map(Object.entries({
  StudySkill:'skill_known',MakeRoom:'space_freed',MergeWater:'water_stacked',Sell:'sale_paid',
  StockWater:'stock_paid',StockReagent:'stock_paid',BuyBag:'bag_paid',EquipBag:'bag_equipped',
  Equip:'gear_equipped',BuyRecipe:'recipe_paid',StudyRecipe:'recipe_known',TakeFlight:'flight_paid',
  ConfirmHome:'home_changed',Cook:'product_increased',EatBuff:'fed_after_portion',Claim:'rewarded'
}));
const trade=new Map(Object.entries({
  HarvestTrade:'node_material',Learn:'rank_book_cap_paid',StockReagent:'reagent_paid',
  Cook:'inputs_and_product',EatBuff:'fed_after_portion',VisitTrainer:'trainer_open',VisitVendor:'merchant_open'
}));
const logs=['combat_log_damage','combat_log_heal','combat_log_aura'];
const auras=['hot_applied','thorns_applied','mark_applied','root_applied','dot_applied'];
function confirmed(a,proof,legacy){
  if(spell.includes(a.Op))return a.Spell>0&&(logs.includes(proof)||a.Op!=='Stomp'&&auras.includes(proof));
  if(physical.get(a.Op)===proof)return true;
  if(a.Trade)return trade.get(a.Op)===proof;
  if(a.Op==='Learn')return ['profession_learned','lesson_known'].includes(proof)||
    legacy&&proof==='trainer_offer_removed';
  return service.get(a.Op)===proof;
}
function uncertain(op,proof,final,legacy){
  switch(proof){
    case 'expired':return final||payment.includes(op)||op==='Claim'||loot.includes(op);
    case 'stale_baseline':case 'observation_invalidated':return final;
    case 'same_stop':return final&&op==='Halt';
    case 'ambiguous_interrupt':return !final&&spell.includes(op);
    case 'ambiguous_service_readback':return final&&payment.includes(op);
    case 'loot_no_capacity':return (legacy||!final)&&loot.includes(op);
    default:return final&&loot.includes(op)&&['loot_timeout','loot_invalidated',
      'loot_life_changed','ambiguous_loot'].includes(proof);
  }
}
function provisional(a,proof){
  if(proof==='loot_partial')return loot.includes(a.Op);
  if(proof==='trainer_offer_removed')return a.Op==='Learn'&&!a.Trade;
  return proof==='journal_rewarded'&&a.Op==='Claim'&&!a.Trade;
}
export function validReadback(a,e,legacy){
  const {result,evidence:proof,final}=e;
  if(!proof)return false;
  if(e.seq===null)return final&&proof==='ended_before_readback'&&
    ['stopped','disconnected','unknown','cancelled'].includes(result);
  if(result==='partial')return (legacy||!final)&&provisional(a,proof);
  if(result==='unknown')return uncertain(a.Op,proof,final,legacy);
  if(!final)return false;
  switch(result){
    case 'confirmed':return confirmed(a,proof,legacy);
    case 'immune':case 'resisted':case 'interrupted':
      return spell.includes(a.Op)&&a.Spell>0&&proof==='combat_log_'+result;
    case 'superseded':return proof==='overlapping_transition';
    case 'opened':return a.Op==='Interact'&&proof==='loot_open';
    case 'empty':return loot.includes(a.Op)&&proof==='loot_empty';
    default:return false;
  }
}
