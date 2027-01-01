# JS test parity

Each JS `it(...)` was read together with the Python test named here. Status is one of: ported, merged into (one Python test covers several JS cases of the same behaviour), or deliberate difference (the reason is also in `python/README.md`).

## execute.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| runs inline and returns before queued work | ported | `test_execute.py::test_execute_inline_and_cycle_guard` |
| runs inside a paused reaction and restores the outer pause | ported | `test_execute.py::test_execute_inside_paused_reaction_restores_outer_pause` |
| refuses to run while another reaction is recording | merged into | `test_execute.py::test_execute_inline_and_cycle_guard` |
| refuses to run while another scheduler is current | ported | `test_execute.py::test_execute_refuses_while_another_scheduler_is_current` |
| does nothing once shutdown has begun | ported | `test_execute.py::test_execute_does_nothing_once_shutdown_has_begun` |
| records reads, logs exceptions, and starts unpaused | ported | `test_execute.py::test_execute_records_reads_logs_exceptions_and_starts_unpaused` |
| restores the outer reaction after an inner exception | ported | `test_execute.py::test_execute_restores_outer_reaction_after_inner_exception` |
| merges a nested run of the same reaction into the outer run | merged into | `test_execute.py::test_execute_inline_and_cycle_guard` |
| keeps a different inline reaction's reads separate | ported | `test_execute.py::test_execute_keeps_a_different_inline_reactions_reads_separate` |
| runs the lambda once per nested call and queues one run after the outermost | ported | `test_execute.py::test_execute_nested_calls_run_lambda_each_time_and_queue_one_run_after` |
| replaces a waiting run, then a later trigger queues one new run | ported | `test_execute.py::test_execute_replaces_waiting_run_then_later_trigger_queues_one` |
| runs nothing when the reaction is disposed | ported | `test_execute.py::test_execute_runs_nothing_when_reaction_is_disposed` |

## reaction.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| follows the full-name example, including a branch that drops a dependency | merged into | `test_reaction.py::test_dynamic_dependency_maintenance` |
| keeps a subscription when the register is read both normally and paused | ported | `test_reaction.py::test_subscription_kept_when_read_normally_and_paused` |
| drops a register that is read only inside pause | merged into | `test_reaction.py::test_pause_context_manager_and_callable_reentrant` |
| sees its own write at once and queues one later run | ported | `test_reaction.py::test_own_write_seen_at_once_and_queues_one_later_run` |
| coalesces triggers that arrive before the run and keeps the first queue position | ported | `test_reaction.py::test_triggers_before_run_coalesce_and_keep_first_queue_position` |
| sends a self-trigger to the end of the queue | ported | `test_reaction.py::test_self_trigger_goes_to_end_of_queue` |
| sees several writes from one reaction together | ported | `test_reaction.py::test_several_writes_from_one_reaction_seen_together` |
| reports current and recording around a pause | merged into | `test_reaction.py::test_pause_context_manager_and_callable_reentrant` |
| resumes after a scope is disposed and ignores a second dispose | merged into | `test_reaction.py::test_pause_scope_double_and_stale_dispose` |
| returns a paused read and restores recording when the function throws | ported | `test_reaction.py::test_pause_returns_value_and_restores_recording_when_function_throws` |
| nests pauses and ends an undisposed pause with the run | merged into | `test_reaction.py::test_pause_context_manager_and_callable_reentrant` |
| does nothing outside a reaction | ported | `test_reaction.py::test_pause_outside_reaction_does_nothing` |
| still triggers writes made while paused | ported | `test_reaction.py::test_writes_made_while_paused_still_trigger` |
| treats a null lambda as empty and ignores null actions | ported | `test_reaction.py::test_null_lambda_is_empty_and_null_actions_ignored` |
| detaches a disposed reaction, including a run that was already queued | merged into | `test_reaction.py::test_disposal_drops_subscriptions_and_skips_queued` |
| finishes a run that disposes itself and ignores reads after that | ported | `test_reaction.py::test_run_that_disposes_itself_ignores_reads_after_dispose` |
| keeps registers read before an exception and keeps the loop going | merged into | `test_reaction.py::test_exceptions_logged_not_propagated` |
| logs a rejected promise returned by a lambda | deliberate difference | Python closes a coroutine returned by a reaction instead of logging a rejected promise; see README Coroutines |
| logs a queued action and continues with the next item | merged into | `test_reaction.py::test_exceptions_logged_not_propagated` |
| disposes every reaction on clear and on reactor dispose | ported | `test_reaction.py::test_clear_and_reactor_dispose_dispose_every_reaction` |

## reactiveArray.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts from a length or an iterable and does not need a scheduler | merged into | `test_reactive_array.py::test_array_construction_and_bad_sources` |
| copies an iterable and keeps later edits of the source off the array | merged into | `test_reactive_array.py::test_array_construction_and_bad_sources` |
| rejects a missing source, null, a non-iterable, a bad length, and bad options | ported | `test_reactive_array.py::test_array_construction_and_bad_sources` |
| keeps a name and compares slots with a custom equals | ported | `test_reactive_array.py::test_array_custom_equals_throwing_equals_and_whole_assignment` |
| does not subscribe or notify while it is constructed | merged into | `test_reactive_array.py::test_array_construction_and_bad_sources` |
| replaces one slot and leaves the others where they are | merged into | `test_reactive_array.py::test_array_per_index_and_diff` |
| keeps an equal write and the stored instance | ported | `test_reactive_array.py::test_array_equal_write_keeps_instance_and_bad_index_rejected` |
| treats NaN as equal and -0 as distinct from 0 | deliberate difference | Python treats -0.0 and 0.0 as equal, unlike JavaScript Object.is; see README Equality |
| rejects an index outside the array and publishes nothing | merged into | `test_reactive_array.py::test_array_equal_write_keeps_instance_and_bad_index_rejected` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `test_reactive_array.py::test_array_iteration_walks_snapshot_and_negative_zero_is_slot_zero` |
| refuses whole-array assignment | merged into | `test_reactive_array.py::test_array_custom_equals_throwing_equals_and_whole_assignment` |
| lets a throwing equals reach the writer and store nothing | merged into | `test_reactive_array.py::test_array_custom_equals_throwing_equals_and_whole_assignment` |
| reruns whole-array readers when a slot changes, not on an equal write | merged into | `test_reactive_array.py::test_array_whole_readers_and_slot_readers` |
| notifies only the slot that changed | ported | `test_reactive_array.py::test_array_whole_readers_and_slot_readers` |
| treats -0 as slot 0 and does not subscribe an index that can never exist | merged into | `test_reactive_array.py::test_array_iteration_walks_snapshot_and_negative_zero_is_slot_zero` |
| reports an uncaught out-of-range read and does not subscribe it | ported | `test_reactive_array.py::test_array_past_end_read_records_nothing_and_picture_is_frozen` |
| enumeration subscribes to the whole array, even when the walk stops early | ported | `test_reactive_array.py::test_array_iteration_subscribes_to_whole_array` |
| does not subscribe when code reads a picture | merged into | `test_reactive_array.py::test_array_past_end_read_records_nothing_and_picture_is_frozen` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| a reaction that writes without reading is not scheduled again | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final picture when a run writes several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| does not subscribe a read made while recording is paused | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| keeps an old picture intact after later writes | merged into | `test_reactive_array.py::test_array_past_end_read_records_nothing_and_picture_is_frozen` |
| reuses the picture when a write is equal | ported | `test_reactive_array.py::test_array_picture_reuse_and_foreign_picture_diff` |
| diffs updated slots in index order, and added or removed only across lengths | merged into | `test_reactive_array.py::test_array_per_index_and_diff` |
| treats a null previous as empty and rejects a foreign value | merged into | `test_reactive_array.py::test_array_picture_reuse_and_foreign_picture_diff` |

## reactiveDictionary.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts empty or from entries and does not need a scheduler | merged into | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| copies an iterable and keeps later edits of the source off the dictionary | ported | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| rejects null, a non-iterable, a bad entry, a null key, and bad options | merged into | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| keeps a name, the first key instance, and compares values with valueEquals | merged into | `test_reactive_dictionary.py::test_dictionary_nan_is_one_key_and_keeps_first_key_instance` |
| orders keys with compare and does not consult keyEquals | deliberate difference | Python has no sorted option on ReactiveDictionary or ReactiveSet; ordering is ReactiveSortedDictionary and ReactiveSortedSet |
| does not subscribe or notify while it is constructed | merged into | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| adds, replaces, and removes keys, and keeps insertion order | merged into | `test_reactive_dictionary.py::test_dictionary_per_key_and_diff` |
| stores null and undefined, and tells a missing key from a stored undefined | deliberate difference | Python has no undefined; None is the only missing value |
| treats NaN as one key and -0 as distinct from 0 | merged into | `test_reactive_dictionary.py::test_dictionary_nan_is_one_key_and_keeps_first_key_instance` |
| keeps the stored key when a value is replaced | ported | `test_reactive_dictionary.py::test_dictionary_nan_is_one_key_and_keeps_first_key_instance` |
| rejects a null key and a bad apply without publishing | ported | `test_reactive_dictionary.py::test_dictionary_apply_rejects_bad_recipe_without_publishing_and_nets_changes` |
| applies removed, then added, then updated, as one net change | ported | `test_reactive_dictionary.py::test_dictionary_apply_orders_removed_added_updated_and_rejects_bad_recipe` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `test_reactive_list.py::test_list_iteration_walks_snapshot` |
| refuses whole-dictionary assignment | ported | `test_reactive_dictionary.py::test_dictionary_refuses_whole_assignment_pointing_to_set` |
| lets a throwing comparer reach the writer and store nothing | ported | `test_reactive_dictionary.py::test_dictionary_throwing_value_comparer_reaches_writer_and_stores_nothing` |
| reruns whole-dictionary readers when the picture changes, not on an equal write | merged into | `test_reactive_dictionary.py::test_dictionary_per_key_and_diff` |
| splits presence from the value, and leaves another key alone | ported | `test_reactive_dictionary.py::test_dictionary_presence_is_separate_from_value` |
| subscribes a missing key and runs again when that key appears | merged into | `test_reactive_dictionary.py::test_dictionary_presence_is_separate_from_value` |
| subscribes get before it throws for a missing key | ported | `test_reactive_dictionary.py::test_dictionary_get_subscribes_before_missing_key_raises` |
| clear notifies keys that were present and leaves an absent key alone | merged into | `test_reactive_dictionary.py::test_dictionary_presence_is_separate_from_value` |
| apply notifies presence only for keys the net change adds or removes | ported | `test_reactive_dictionary.py::test_dictionary_apply_notifies_presence_only_for_added_or_removed_keys` |
| enumeration and keys subscribe to the whole dictionary | ported | `test_reactive_dictionary.py::test_dictionary_enumeration_subscribes_to_whole_dictionary` |
| does not subscribe when code reads a picture | ported | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| a reaction that writes without reading is not scheduled again | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final picture when a run writes several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| does not subscribe a read made while recording is paused | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| keeps an old picture intact after later writes | merged into | `test_reactive_dictionary.py::test_dictionary_construction_copies_source_and_picture_reads_do_not_subscribe` |
| reuses the picture when a write is equal | merged into | `test_reactive_dictionary.py::test_dictionary_per_key_and_diff` |
| diffs unsorted changes as removals and updates, then additions | merged into | `test_reactive_dictionary.py::test_dictionary_per_key_and_diff` |
| diffs a sorted dictionary in key order | deliberate difference | Python has no sorted option on ReactiveDictionary or ReactiveSet; ordering is ReactiveSortedDictionary and ReactiveSortedSet |
| treats a null previous as empty and rejects a picture from another dictionary | ported | `test_reactive_dictionary.py::test_dictionary_diff_rejects_picture_from_another_dictionary` |

## reactiveHashedDictionary.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and rejecting null keys | merged into | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_subscriptions_and_diff` |
| follows custom keyEquals/keyHash (including constant/negative hashes) and keeps stored key | ported | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_custom_key_equals_and_constant_hash` |
| diffs accurately across collisions, shares untouched branches, and rejects cross-owner diff | ported | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_shares_untouched_branches_across_edits` |
| supports atomic apply and matches a reference Map under constant hash + random edits | ported | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_apply_and_seeded_random_edits_under_constant_hash` |
| subscribes granularly to presence, value, paused reads, and get-before-throw | merged into | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_subscriptions_and_diff` |
| exposes Version static property | merged into | `test_reactive_hashed_dictionary.py::test_hashed_dictionary_diff_rejects_picture_from_another_collection` |

## reactiveHashedSet.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and supporting null/NaN/objects | merged into | `test_reactive_hashed_set.py::test_hashed_set_subscriptions_and_diff` |
| follows custom equals and hash, including constant and negative hashes | ported | `test_reactive_hashed_set.py::test_hashed_set_custom_equals_and_constant_hash` |
| works with custom equals even when hash is omitted | merged into | `test_reactive_hashed_set.py::test_hashed_set_custom_equals_and_constant_hash` |
| reports net added, removed, and updated (replaced instance) in diff | ported | `test_reactive_hashed_set.py::test_hashed_set_shares_untouched_branches_and_diffs_net_changes` |
| matches a reference Set across 400 randomized edits with mixed hashes | ported | `test_reactive_hashed_set.py::test_hashed_set_bulk_and_seeded_random_edits` |
| triggers whole-set and per-element presence reactions accurately | merged into | `test_reactive_hashed_set.py::test_hashed_set_subscriptions_and_diff` |
| exposes Version static property | merged into | `test_reactive_hashed_set.py::test_hashed_set_diff_rejects_picture_from_another_collection` |

## reactiveList.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `test_reactive_list.py::test_list_construction_copies_source_and_exposes_version` |
| copies an iterable and keeps later edits of the source off the list | ported | `test_reactive_list.py::test_list_construction_copies_source_and_exposes_version` |
| rejects null, a non-iterable, and a bad options value | merged into | `test_reactive_list.py::test_list_construction_copies_source_and_exposes_version` |
| keeps a name and compares elements with a custom equals | ported | `test_reactive_list.py::test_list_custom_equals_and_throwing_equals_and_whole_assignment` |
| does not subscribe or notify while it is constructed | ported | `test_reactive_list.py::test_list_construction_does_not_subscribe_creator` |
| inserts at the start, middle, and end | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| rejects an insert outside 0..count and leaves the list | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| removes the first match and reports a miss | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| removes by index and rejects an index outside the list | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| replaces an element, keeps an equal write, and rejects a bad index | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| treats NaN as equal and -0 as distinct from 0 | merged into | `test_reactive_list.py::test_list_nan_equal_and_negative_zero_is_python_equal` |
| walks a snapshot, so a write during iteration does not change the walk | ported | `test_reactive_list.py::test_list_iteration_walks_snapshot` |
| reruns count and value readers when the picture changes, not on an equal write | merged into | `test_reactive_list.py::test_list_per_index_count_and_presence_subscriptions` |
| follows indexes across an insert and leaves earlier positions alone | merged into | `test_reactive_list.py::test_list_indexes_follow_insert_and_removal` |
| follows indexes across a removal, including a position that becomes absent | ported | `test_reactive_list.py::test_list_indexes_follow_insert_and_removal` |
| skips a shifted position whose value is still equal | ported | `test_reactive_list.py::test_list_shifted_position_with_equal_value_is_skipped` |
| notifies only the replaced position, and presence only when a count crosses | merged into | `test_reactive_list.py::test_list_per_index_count_and_presence_subscriptions` |
| runs a past-end read when a later write makes that position present | ported | `test_reactive_list.py::test_list_past_end_read_runs_when_position_becomes_present` |
| subscribes a past-end read that the reaction does not catch | merged into | `test_reactive_list.py::test_list_past_end_read_runs_when_position_becomes_present` |
| does not subscribe a negative index | merged into | `test_reactive_list.py::test_list_negative_and_oob_index_semantics` |
| tracks presence across copies, replacement, and clear | merged into | `test_reactive_list.py::test_list_clear_notifies_occupied_positions_and_present_values` |
| clear notifies the whole list, occupied positions, and values that were present | ported | `test_reactive_list.py::test_list_clear_notifies_occupied_positions_and_present_values` |
| does nothing when clear is called on an empty list | merged into | `test_reactive_list.py::test_list_clear_notifies_occupied_positions_and_present_values` |
| reads the whole list from indexOf, including when that index does not move | ported | `test_reactive_list.py::test_list_index_of_subscribes_to_whole_list` |
| enumeration subscribes to the whole list, even when the walk is empty or stops early | merged into | `test_reactive_list.py::test_list_index_of_subscribes_to_whole_list` |
| does not subscribe when code reads a picture | ported | `test_reactive_list.py::test_list_picture_reads_do_not_subscribe_and_picture_is_frozen` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| a reaction that writes without reading is not scheduled again | ported | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final picture when a run writes several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| does not subscribe a read made while recording is paused | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | ported | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| keeps an old picture intact after later writes | merged into | `test_reactive_list.py::test_list_picture_reads_do_not_subscribe_and_picture_is_frozen` |
| reuses the picture when a write is equal | merged into | `test_reactive_list.py::test_list_insert_remove_and_replace_edits` |
| diffs updated, added, and removed entries in index order | ported | `test_reactive_list.py::test_list_diff_orders_updates_added_and_removed` |
| shows a middle insert as updates at the shifted indexes and an add at the tail | merged into | `test_reactive_list.py::test_list_diff_orders_updates_added_and_removed` |
| treats a null previous as empty and rejects a foreign value | merged into | `test_reactive_list.py::test_list_picture_reads_do_not_subscribe_and_picture_is_frozen` |
| distinguishes null and undefined, including presence | deliberate difference | Python has no undefined; None is the only missing value |
| removes only the first of several equal elements | ported | `test_reactive_list.py::test_list_removes_only_first_equal_element_and_rejects_bad_indexes` |
| rejects negative and non-integer indexes without publishing | merged into | `test_reactive_list.py::test_list_removes_only_first_equal_element_and_rejects_bad_indexes` |
| refuses whole-list assignment | merged into | `test_reactive_list.py::test_list_custom_equals_and_throwing_equals_and_whole_assignment` |
| lets a throwing equals reach the writer and store nothing | merged into | `test_reactive_list.py::test_list_custom_equals_and_throwing_equals_and_whole_assignment` |

## reactiveMultiDictionary.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts empty or from pairs and does not need a scheduler | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| copies an iterable and keeps later edits of the source off the multi-dictionary | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| rejects null, a non-iterable, a bad pair, a null key, and bad options | merged into | `test_reactive_multi_dictionary.py::test_multi_set_replaces_pairs_and_rejected_apply_leaves_them` |
| keeps a name, the first instances, and compares with keyEquals and valueEquals | ported | `test_reactive_multi_dictionary.py::test_multi_custom_key_and_value_equality_keeps_first_instances` |
| orders keys and values with compare and does not consult equals | ported | `test_reactive_multi_dictionary.py::test_multi_compare_orders_keys_and_values_without_equals` |
| does not subscribe or notify while it is constructed | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| adds, removes, and clears pairs and keeps insertion order | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| distinguishes a missing key, a stored undefined, and null | deliberate difference | Python has no undefined; None is the only missing value |
| treats NaN as one value and -0 as distinct from 0 | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_nan_keys_and_values_unify` |
| keeps the stored key and value when set sees an equal pair | merged into | `test_reactive_multi_dictionary.py::test_multi_custom_key_and_value_equality_keeps_first_instances` |
| appends new keys and leaves survivors in insertion order | merged into | `test_reactive_multi_dictionary.py::test_multi_compare_orders_keys_and_values_without_equals` |
| replaces the pairs in one write and leaves them unchanged when apply is rejected | ported | `test_reactive_multi_dictionary.py::test_multi_set_replaces_pairs_and_rejected_apply_leaves_them` |
| runs removed before added, and an instance swap is not aligned back | ported | `test_reactive_multi_dictionary.py::test_multi_apply_runs_removed_before_added` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `test_reactive_list.py::test_list_iteration_walks_snapshot` |
| refuses whole-collection assignment through value, setValue, and exchange | ported | `test_reactive_multi_dictionary.py::test_multi_refuses_whole_assignment_pointing_to_set` |
| lets a throwing comparer reach the writer and store nothing | merged into | `test_reactive_multi_dictionary.py::test_multi_custom_key_and_value_equality_keeps_first_instances` |
| reruns whole-collection readers when the picture changes, not on an equal write | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| splits key presence from the group, and leaves another key alone | ported | `test_reactive_multi_dictionary.py::test_multi_key_presence_separate_from_group_and_missing_key_subscribes` |
| subscribes a missing key and runs again when any value appears under it | merged into | `test_reactive_multi_dictionary.py::test_multi_key_presence_separate_from_group_and_missing_key_subscribes` |
| clear notifies keys that were present and leaves an absent key alone | merged into | `test_reactive_multi_dictionary.py::test_multi_key_presence_separate_from_group_and_missing_key_subscribes` |
| notifies presence only for keys the net change adds or removes | merged into | `test_reactive_multi_dictionary.py::test_multi_apply_runs_removed_before_added` |
| a group read reruns when a different value under that key changes | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| enumeration and keys subscribe to the whole multi-dictionary | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| does not subscribe when code reads a picture or the sort flags | merged into | `test_reactive_multi_dictionary.py::test_multi_reuses_empty_picture_after_last_pair_leaves` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| a reaction that writes without reading is not scheduled again | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final picture when a run writes several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| does not subscribe a read made while recording is paused | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| keeps an old picture intact after later writes | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_pair_presence_and_foreign_diff` |
| reuses the empty picture after the last pair leaves | ported | `test_reactive_multi_dictionary.py::test_multi_reuses_empty_picture_after_last_pair_leaves` |
| diffs unsorted pairs as removals then additions, in enumeration order | merged into | `test_reactive_multi_dictionary.py::test_multi_dictionary_subscriptions_and_diff` |
| diffs a sorted multi-dictionary in key order and value order | merged into | `test_reactive_multi_dictionary.py::test_multi_compare_orders_keys_and_values_without_equals` |
| treats a null previous as empty and rejects a picture from another multi-dictionary | ported | `test_reactive_multi_dictionary.py::test_multi_dictionary_pair_presence_and_foreign_diff` |

## reactiveQueue.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `test_reactive_queue.py::test_queue_construction_copies_source_and_rejects_none` |
| copies an iterable, keeps duplicates, and ignores later edits of the source | ported | `test_reactive_queue.py::test_queue_construction_copies_source_and_rejects_none` |
| rejects null, a non-iterable, and a bad options value | merged into | `test_reactive_queue.py::test_queue_construction_copies_source_and_rejects_none` |
| has no picture and does not compare elements | deliberate difference | Python exposes the queue snapshot as a tuple through .value; see README Pictures and collection API |
| does not subscribe or notify while it is constructed | merged into | `test_reactive_queue.py::test_queue_construction_copies_source_and_rejects_none` |
| is first in, first out, and can add or take at either end | ported | `test_reactive_queue.py::test_queue_fifo_both_ends_and_empty_pop` |
| distinguishes an empty pop from a stored undefined, null, NaN, or -0 | merged into | `test_reactive_queue.py::test_queue_fifo_both_ends_and_empty_pop` |
| clears every element and leaves an empty queue alone | ported | `test_reactive_queue.py::test_queue_clear_empties_and_leaves_empty_queue_alone` |
| takes each element once from either end | merged into | `test_reactive_queue.py::test_queue_double_ended_and_head_tail_signals` |
| wakes the head only when that end changes, and the tail and count on their own | ported | `test_reactive_queue.py::test_queue_double_ended_and_head_tail_signals` |
| takes buffered items one per run and runs once more when the pop finds the queue empty | ported | `test_reactive_queue.py::test_queue_consumer_takes_one_item_per_run_and_follows_up_when_empty` |
| follows the same run counts at the tail | merged into | `test_reactive_queue.py::test_queue_tail_consumer_takes_one_per_run_and_draining_follows_up_once` |
| drains a queue in one run and follows up once | ported | `test_reactive_queue.py::test_queue_tail_consumer_takes_one_per_run_and_draining_follows_up_once` |
| wakes a waiting reader at either end when an element is added to an empty queue | merged into | `test_reactive_queue.py::test_queue_empty_pop_subscribes_and_next_push_delivers` |
| subscribes count, including while the queue is empty, and again on every size change | ported | `test_reactive_queue.py::test_queue_count_reruns_on_every_size_change` |
| subscribes an empty pop that throws, then delivers the next push | ported | `test_reactive_queue.py::test_queue_empty_pop_subscribes_and_next_push_delivers` |
| still schedules a follow-up when the same run pushes and then pops | ported | `test_reactive_queue.py::test_queue_push_then_pop_in_same_run_still_schedules_follow_up` |
| drops the head watch when a later run does not pop | ported | `test_reactive_queue.py::test_queue_head_watch_dropped_when_later_run_does_not_pop` |
| a paused pop consumes the element and does not subscribe | ported | `test_reactive_queue.py::test_queue_paused_pop_consumes_without_subscribing` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| writes record nothing, so a reaction that only writes is not scheduled again | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final count when a run changes the size several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| lets an outside pop take the element a waiting reaction would have taken | merged into | `test_reactive_queue.py::test_queue_shared_items_are_taken_once_across_reactions` |
| shares items between reactions so each element is taken once | ported | `test_reactive_queue.py::test_queue_shared_items_are_taken_once_across_reactions` |

## reactiveSet.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| starts empty or from an iterable and does not need a scheduler | merged into | `test_reactive_set.py::test_set_construction_keeps_first_instance_and_copies_source` |
| keeps the first instance, copies the iterable, and accepts an options object | ported | `test_reactive_set.py::test_set_construction_keeps_first_instance_and_copies_source` |
| rejects null, a non-iterable, and a bad options value | merged into | `test_reactive_set.py::test_set_construction_keeps_first_instance_and_copies_source` |
| orders a sorted set with compare and does not consult equals | deliberate difference | Python has no sorted option on ReactiveDictionary or ReactiveSet; ordering is ReactiveSortedDictionary and ReactiveSortedSet |
| does not subscribe or notify while it is constructed | merged into | `test_reactive_set.py::test_set_construction_keeps_first_instance_and_copies_source` |
| adds, removes, and clears, and keeps insertion order | merged into | `test_reactive_set.py::test_set_per_item_and_diff` |
| keeps the stored instance when the element is added or set again | merged into | `test_reactive_set.py::test_set_custom_equals_matches_and_keeps_first_instance` |
| treats NaN as one element and -0 as distinct from 0 | merged into | `test_reactive_set.py::test_set_nan_is_one_element` |
| distinguishes null and undefined | deliberate difference | Python has no undefined; None is the only missing value |
| replaces the whole set in one write and leaves it unchanged when apply is rejected | ported | `test_reactive_set.py::test_set_bulk_set_and_apply` |
| runs removed, then added, then updated, and publishes one picture | merged into | `test_reactive_set.py::test_set_bulk_set_and_apply` |
| walks a snapshot, so a write during iteration does not change the walk | merged into | `test_reactive_list.py::test_list_iteration_walks_snapshot` |
| refuses whole-set assignment through value, setValue, and exchange | ported | `test_reactive_set.py::test_set_refuses_whole_assignment_pointing_to_set` |
| lets a throwing equals or compare reach the writer and store nothing | ported | `test_reactive_set.py::test_set_throwing_equals_reaches_writer_and_stores_nothing` |
| reruns whole-set readers when the picture changes, not on an equal write | merged into | `test_reactive_set.py::test_set_per_item_and_diff` |
| notifies presence only for the element that was added or removed | merged into | `test_reactive_set.py::test_set_per_item_and_diff` |
| clear notifies elements that were present and leaves an absent element alone | merged into | `test_reactive_set.py::test_set_custom_equals_presence_subscription` |
| an instance update notifies the whole set and not presence | ported | `test_reactive_set.py::test_set_apply_updated_replaces_instance_without_presence_change` |
| set notifies presence only for elements the membership change added or removed | merged into | `test_reactive_set.py::test_set_apply_updated_replaces_instance_without_presence_change` |
| enumeration subscribes to the whole set, even when the walk is empty or stops early | merged into | `test_reactive_set.py::test_set_per_item_and_diff` |
| does not subscribe when code reads a picture | ported | `test_reactive_set.py::test_set_picture_reads_do_not_subscribe_and_empty_picture_is_reused` |
| coalesces several writes into one scheduled run and does not run them inline | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| a reaction that writes without reading is not scheduled again | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| sees the final picture when a run writes several times | merged into | `test_reactive_list.py::test_list_writes_coalesce_and_writer_is_not_rescheduled` |
| does not subscribe a read made while recording is paused | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run a disposed reaction, including one already queued | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| does not run reactions after the reactor is disposed | merged into | `test_reactive_list.py::test_list_paused_reads_do_not_subscribe_and_disposal_stops_runs` |
| keeps an old picture intact after later writes | merged into | `test_reactive_set.py::test_set_picture_reads_do_not_subscribe_and_empty_picture_is_reused` |
| reuses the empty picture and the current picture when nothing changes | merged into | `test_reactive_set.py::test_set_picture_reads_do_not_subscribe_and_empty_picture_is_reused` |
| diffs unsorted changes as removals and updates, then additions | merged into | `test_reactive_set.py::test_set_per_item_and_diff` |
| diffs a sorted set in compare order | deliberate difference | Python has no sorted option on ReactiveDictionary or ReactiveSet; ordering is ReactiveSortedDictionary and ReactiveSortedSet |
| treats a null previous as empty and rejects a picture from another set | ported | `test_reactive_set.py::test_set_diff_rejects_picture_from_another_set` |

## reactiveSortedDictionary.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| constructs empty or from entries, keeping first value and sorting by key | merged into | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_order_subscriptions_and_diff` |
| rejects null keys and accepts null/undefined values | deliberate difference | Python has no undefined; None is the only missing value |
| keeps stored key instance on value update and propagates throwing valueEquals | merged into | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_order_subscriptions_and_diff` |
| diffs in comparer order, shares blocks, and rejects cross-owner diff | ported | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_shares_blocks_and_diffs_in_key_order` |
| supports atomic apply and exchange | ported | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_apply_and_seeded_random_edits` |
| matches a reference Map across 400 randomized edits | merged into | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_apply_and_seeded_random_edits` |
| subscribes granularly to presence vs value and subscribes before get throws | merged into | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_order_subscriptions_and_diff` |
| exposes Version static property | merged into | `test_reactive_sorted_dictionary.py::test_sorted_dictionary_diff_rejects_picture_from_another_collection` |

## reactiveSortedSet.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| constructs empty or from items, keeping first instance and sorting in order | merged into | `test_reactive_sorted_set.py::test_sorted_set_order_subscriptions_and_diff` |
| rejects null or non-iterable items and invalid options | merged into | `test_reactive_sorted_set.py::test_sorted_set_descending_comparer_and_bulk_changes` |
| sorts null first with default compare | merged into | `test_reactive_sorted_set.py::test_sorted_set_order_subscriptions_and_diff` |
| supports descending comparer for enumeration and diff | ported | `test_reactive_sorted_set.py::test_sorted_set_descending_comparer_and_bulk_changes` |
| keeps held pictures immutable and shares untouched blocks across edits | ported | `test_reactive_sorted_set.py::test_sorted_set_shares_untouched_blocks_and_keeps_old_picture` |
| throws ReactiveException when diffing pictures from different sets | ported | `test_reactive_sorted_set.py::test_sorted_set_diff_rejects_picture_from_another_collection` |
| supports clear, set (keeping stored instances), and atomic apply | merged into | `test_reactive_sorted_set.py::test_sorted_set_descending_comparer_and_bulk_changes` |
| builds, sorts, and empties cleanly for every size 0..60 | merged into | `test_reactive_sorted_set.py::test_sorted_set_matches_reference_across_seeded_random_edits` |
| matches a reference Set across 400 randomized edits | ported | `test_reactive_sorted_set.py::test_sorted_set_matches_reference_across_seeded_random_edits` |
| triggers whole-set and per-element presence reactions accurately | ported | `test_reactive_sorted_set.py::test_sorted_set_presence_reactions` |
| exposes Version static property | merged into | `test_reactive_sorted_set.py::test_sorted_set_diff_rejects_picture_from_another_collection` |

## register.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| stores the initial value and does not trigger | merged into | `test_register.py::test_register_initial_and_read_write` |
| uses undefined when no initial value is given | deliberate difference | Python uses None when no initial value is given; there is no undefined |
| keeps its name | merged into | `test_register.py::test_register_initial_and_read_write` |
| uses Object.is, so NaN matches and -0 does not match 0 | merged into | `test_register.py::test_register_nan_equality` |
| uses a custom equals function | merged into | `test_register.py::test_register_custom_equals_and_throwing_equals` |
| lets a throwing equals reach the writer and stores nothing | merged into | `test_register.py::test_register_custom_equals_and_throwing_equals` |
| rejects an equals option that is not a function | merged into | `test_register.py::test_register_custom_equals_and_throwing_equals` |
| setValue reports whether the value changed and exchange does not subscribe | merged into | `test_register.py::test_exchange_does_not_subscribe_the_writer` |
| subscribes on read and reruns readers when the value changes | merged into | `test_register.py::test_register_initial_and_read_write` |
| reruns readers when triggered and ignores a paused read | merged into | `test_register.py::test_signal_paused_read_does_not_subscribe` |

## scheduler.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| uses the current scheduler, then the default, and throws when both are missing | merged into | `test_scheduler.py::test_reactor_uses_current_scheduler_before_default` |
| rejects an empty name and runs work passed to run | ported | `test_scheduler.py::test_scheduler_rejects_empty_name_and_run_executes_inline` |
| refuses run while another scheduler is current | ported | `test_scheduler.py::test_run_refuses_while_another_scheduler_is_current` |
| runs due reactions queued before the turn together on the first microtask | merged into | `test_scheduler.py::test_due_reactions_and_twenty_actions_run_in_one_turn` |
| does not run queued work after shutdown, and a second shutdown does nothing | ported | `test_scheduler.py::test_shutdown_drops_queued_work_and_second_shutdown_does_nothing` |
| lets the running reaction finish and be the last work | ported | `test_scheduler.py::test_shutdown_lets_running_reaction_finish_as_last_work` |
| shuts every scheduler down and does not wait for the current one | ported | `test_scheduler.py::test_reactive_shutdown_stops_every_scheduler_without_waiting_for_current` |
| warns when no handler is attached and when a handler throws | ported | `test_scheduler.py::test_missing_or_throwing_exception_handler_warns` |
| runs a reaction on a microtask and a delay on a timer | merged into | `test_scheduler.py::test_asyncio_scheduler_basic_and_delayed` |
| does not move time until advance is called | ported | `test_scheduler.py::test_fake_clock_moves_only_on_advance` |
| drains twenty due actions in one scheduled turn | ported | `test_scheduler.py::test_due_reactions_and_twenty_actions_run_in_one_turn` |
| yields with setTimeout(0) when the item budget is used up, then resumes | merged into | `test_scheduler.py::test_batch_item_cap_yields_with_timer` |
| yields when the time budget is used up, then resumes | ported | `test_scheduler.py::test_batch_time_budget_yields_then_resumes` |
| stops the batch when shutdown is called inside an item | ported | `test_scheduler.py::test_batch_stops_when_shutdown_called_inside_item` |
| lets a reaction that retriggers itself yield, so shutdown can finish | ported | `test_scheduler.py::test_self_retriggering_reaction_yields_so_shutdown_can_finish` |
| rejects a negative batch budget | ported | `test_scheduler.py::test_negative_batch_budget_rejected` |

## semantics.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| updates a computed register only when the result changes | merged into | `test_semantics.py::test_reactive_object_preserves_collections_and_computed_dedupes` |
| disposes a replaced computed value after the write | merged into | `test_reaction.py::test_computed_and_dispose_old` |
| leaves the computed register unchanged when the function throws | ported | `test_semantics.py::test_computed_unchanged_when_function_throws_and_dispose_stops_updates` |
| records nothing when the same function is called outside a reaction | merged into | `test_semantics.py::test_read_inside_equals_is_attributed_to_running_reaction` |
| queues a reaction created by another reaction | ported | `test_semantics.py::test_reaction_created_by_another_reaction_is_queued` |
| attributes a read inside equals to the running reaction | ported | `test_semantics.py::test_read_inside_equals_is_attributed_to_running_reaction` |
| queues every reader without changing the value | merged into | `test_semantics.py::test_manual_trigger_queues_readers_without_subscribing` |
| does not subscribe during a trigger | ported | `test_semantics.py::test_manual_trigger_queues_readers_without_subscribing` |

## timing.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| runs a delayed trigger at the earliest requested time | merged into | `test_timing.py::test_run_after_and_timedelta` |
| moves a future start to now when an ordinary trigger or a write arrives | ported | `test_timing.py::test_ordinary_trigger_or_write_moves_future_start_to_now` |
| holds a queued reaction until the later suspension | ported | `test_timing.py::test_later_suspension_holds_queued_reaction` |
| does not run a reaction that is only suspended | ported | `test_timing.py::test_suspension_alone_does_not_run_reaction` |
| lets a run schedule its own next time, and a hold remembers a trigger | merged into | `test_timing.py::test_run_not_before_holds_trigger` |
| runs at the later of a future start and a suspension | ported | `test_timing.py::test_later_of_future_start_and_suspension_wins` |
| clears a suspension when the reaction is disposed | ported | `test_timing.py::test_dispose_clears_suspension` |
| waits to run a delayed action and drops it when shutdown begins | ported | `test_timing.py::test_delayed_action_waits_and_is_dropped_when_shutdown_begins` |
| rejects a negative delay | ported | `test_timing.py::test_negative_or_nan_delay_rejected` |

## unwrap.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| reads and writes a plain register property as its value | merged into | `test_unwrap.py::test_unwrap_subscribes_on_read_not_on_write_and_leaves_plain_fields` |
| subscribes a reaction on read and reruns it on write | merged into | `test_unwrap.py::test_unwrap_subscribes_on_read_not_on_write_and_leaves_plain_fields` |
| does not subscribe a write, and leaves plain fields alone | ported | `test_unwrap.py::test_unwrap_subscribes_on_read_not_on_write_and_leaves_plain_fields` |
| stores a register assigned to a new property and unwraps it afterwards | merged into | `test_unwrap.py::test_unwrap_stores_register_assigned_later_and_keeps_list` |
| keeps a ReactiveList property as the list | merged into | `test_unwrap.py::test_unwrap_stores_register_assigned_later_and_keeps_list` |
| throws a TypeError for null, undefined, and primitives | ported | `test_unwrap.py::test_unwrap_rejects_none_and_primitives` |
| stores registers assigned after super() and unwraps them on read | merged into | `test_unwrap.py::test_reactive_field_descriptor` |
| reads and writes through methods, and keeps instanceof | merged into | `test_unwrap.py::test_reactive_object_methods_subscribe_and_bare_instance` |
| subscribes reactions to reads through the object and methods | ported | `test_unwrap.py::test_reactive_object_methods_subscribe_and_bare_instance` |
| keeps a ReactiveList field as the list | merged into | `test_unwrap.py::test_unwrap_leaves_register_subclasses_intact` |
| works for a bare ReactiveObject | merged into | `test_unwrap.py::test_reactive_object_methods_subscribe_and_bare_instance` |

## when.test.js

| JS case | Status | Python counterpart or reason |
|---|---|---|
| runs the action once when the predicate is already true, but not inline | ported | `test_when.py::test_when_already_true_runs_once_not_inline_and_drops_reaction` |
| waits until a later write makes the predicate true | merged into | `test_when.py::test_when_queued_fires_once_and_runs_paused` |
| checks a predicate over several registers and ignores changes that leave it false | ported | `test_when.py::test_when_predicate_over_several_registers` |
| does not subscribe to a register the predicate stopped reading | ported | `test_when.py::test_when_drops_register_predicate_stopped_reading` |
| fires only once and drops its reaction, so later writes do not check again | merged into | `test_when.py::test_when_already_true_runs_once_not_inline_and_drops_reaction` |
| does not run again when the action writes a register the predicate read | ported | `test_when.py::test_when_action_writing_predicate_register_does_not_rerun` |
| runs the action paused, so registers it reads do not become dependencies | merged into | `test_when.py::test_when_queued_fires_once_and_runs_paused` |
| treats a truthy predicate result as true | merged into | `test_when.py::test_when_truthy_predicate_and_null_action` |
| accepts a null action and still discards the waiting reaction | ported | `test_when.py::test_when_truthy_predicate_and_null_action` |
| is cancelled by disposing the reactor before the condition holds | merged into | `test_when.py::test_when_cancelled_by_clear_or_dispose` |
| is cancelled by clearing the reactor, and by disposal before the first check | merged into | `test_when.py::test_when_on_disposed_reactor_creates_nothing_and_dispose_before_first_check_cancels` |
| creates nothing on a disposed reactor | ported | `test_when.py::test_when_on_disposed_reactor_creates_nothing_and_dispose_before_first_check_cancels` |
| reports an exception from the predicate and keeps waiting | ported | `test_when.py::test_when_exception_in_condition_keeps_waiting` |
| reports an exception from the action, which has already been discarded | ported | `test_when.py::test_when_action_exception_is_reported_after_discard` |
| runs on the reactor's explicit scheduler, not on another one | merged into | `test_when.py::test_when_runs_on_reactors_scheduler` |
| uses the default scheduler when the reactor is created without one | merged into | `test_when.py::test_when_runs_on_reactors_scheduler` |
| uses the ambient scheduler when the reactor is created during its turn | ported | `test_when.py::test_when_runs_on_reactors_scheduler` |
