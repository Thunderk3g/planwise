# Which GitHub backup releases to delete (architecture.md 9.4).
# Input: array of {tag, created ("2026-12-01T20:15:00Z"), manifest} for every backup release.
# Output: array of tags to delete.
# Keeps: the 7 newest verified nightly backups; the newest verified nightly backup of each of
# the last 4 ISO weeks; every release named in a kept backup's attachment chain.
# Never deletes anything at or after the newest verified backup, so a failing run can never
# push the last good copies out.
def epoch: sub("[.][0-9]+Z$"; "Z") | fromdateiso8601;
def week: epoch | strftime("%G-W%V");

. as $all
| ([ $all[] | select(.manifest.verified == true and .manifest.kind == "nightly") ]
   | sort_by(.created | epoch) | reverse) as $verified
| if ($verified | length) == 0 then []
  else
    ($verified[0].created | epoch) as $newest
    | ($verified[:7] | map(.tag)) as $daily
    | ($verified | group_by(.created | week) | map(max_by(.created | epoch))
       | sort_by(.created | epoch) | reverse | .[:4] | map(.tag)) as $weekly
    | ($daily + $weekly | unique) as $kept
    | ([ $verified[] | select(.tag as $t | any($kept[]; . == $t))
         | (.manifest.attachments.chain // []) ] | add // []) as $chains
    | ($kept + $chains | unique) as $keep
    | [ $all[]
        | select((.tag as $t | any($keep[]; . == $t) | not) and ((.created | epoch) < $newest))
        | .tag ]
  end
