$(git merge-base HEAD $(git for-each-ref --format='%(objectname)' refs/remotes/origin/{{base}} refs/heads/{{base}}))
