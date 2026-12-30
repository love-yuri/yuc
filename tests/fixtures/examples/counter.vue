<script setup lang="ts">
import { ref } from 'yuri-ui';

const count = ref(0);

function add(): void {
  count.value++;
}

function reset(): void {
  count.value = 0;
}
</script>

<template>
  <HBox class="gap-2">
    <Label>{{ count }}</Label>
    <Button @click="add">加一</Button>
    <Button :enabled="count > 0" @click="reset">重置</Button>
  </HBox>
</template>
